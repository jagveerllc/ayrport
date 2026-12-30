using Ayrport.Api.Startup;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Jagveer.Platform.Contracts.Problems;
using MediatR;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// Takes a file of a <see cref="PendingWork"/>, from its link or from the chat, in the name of the person who asked for the
/// work. The commands are the studio's own, so the same access, limits and checks apply.
/// </summary>
public sealed class WorkFiles(ISender sender, SubjectRateLimits limits)
{
    /// <exception cref="ProblemException">The file isn't taken.</exception>
    public async Task<PendingWork> TakeAsync(PendingWork work, int index, Stream body, long? length, CancellationToken ct)
    {
        if (index < 0 || index >= work.Plan.Files.Length) throw new RuleException(404);
        var file = work.Plan.Files[index];
        if (work.State != PendingWorkState.Waiting || file.Id is not null) throw Received();
        var id = file.Kind switch
        {
            WorkFileKinds.Picture => await PictureAsync(work, file, body, length, ct),
            WorkFileKinds.Build => await BuildAsync(work, body, length, ct),
            _ => throw new RuleException(400, "Use an artifact archive or listing artwork.")
        };
        if (await sender.Send(new AttachWorkFileCommand(work.Id, index, id), CancellationToken.None) is { } changed)
            return changed;
        // The same file came twice at once. A build stays as an inactive release.
        if (file.Kind == WorkFileKinds.Picture)
            await sender.Send(new DeleteGameMediaCommand(work.Subject, work.WorkspaceId, work.GameId, id), CancellationToken.None);
        throw Received();
    }

    private static RuleException Received() => new(409, "This file has arrived already.");

    private async Task<Guid> PictureAsync(PendingWork work, WorkFile file, Stream body, long? length, CancellationToken ct)
    {
        if (length > GameMediaLimits.MaxBytes) throw TooLarge();
        using var content = new MemoryStream();
        var chunk = new byte[64 * 1024];
        while (await body.ReadAsync(chunk, ct) is > 0 and var read)
        {
            if (content.Length + read > GameMediaLimits.MaxBytes) throw TooLarge();
            content.Write(chunk, 0, read);
        }
        // Artwork is part of the listing as soon as it is ready. The pictures of a version go with a work that never became one.
        var result = await sender.Send(new UploadGameMediaCommand(work.Subject, work.WorkspaceId, work.GameId,
            file.Role ?? "illustration", file.AltText, file.Caption, content.ToArray(), work.Plan.DraftOnly,
            work.Plan.Artwork ? null : work.Id), ct);
        return result.Outcome == MediaOutcome.Ok ? result.Value!.Id : throw ApiProblems.Of(GameMediaEndpoints.Problem(result));

        static ProblemException TooLarge() => ApiProblems.Of(GameMediaEndpoints.TooLarge());
    }

    private async Task<Guid> BuildAsync(PendingWork work, Stream body, long? length, CancellationToken ct)
    {
        if (!limits.TryUpload("sub:" + work.Subject)) throw new RateLimitedException(TimeSpan.FromMinutes(1));
        var result = await sender.Send(new UploadPackageCommand(work.Subject, work.WorkspaceId, work.GameId, length,
            "application/zip", body, work.Plan.Version, ReleaseSchema: GamePackageManifest.ArtifactSchemaVersion), ct);
        return result.Outcome == StudioOutcome.Ok ? result.Value!.Id : throw ApiProblems.Of(StudioProblems.For(result.Outcome));
    }
}
