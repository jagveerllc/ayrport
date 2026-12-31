using Ayrport.Api.Startup;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Jagveer.Platform.Contracts.Problems;
using MediatR;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// Takes a file of a <see cref="PendingVersion"/>, from its link or from the chat, in the name of the person who asked for the
/// version. The commands are the studio's own, so the same access, limits and checks apply.
/// </summary>
public sealed class VersionFiles(ISender sender, SubjectRateLimits limits)
{
    /// <exception cref="ProblemException">The file isn't taken.</exception>
    public async Task<PendingVersion> TakeAsync(PendingVersion version, int index, Stream body, long? length, CancellationToken ct)
    {
        if (index < 0 || index >= version.Plan.Files.Length) throw new RuleException(404);
        var file = version.Plan.Files[index];
        if (version.State != PendingVersionState.Waiting || file.Id is not null) throw Received();
        var id = file.Kind switch
        {
            VersionFileKinds.Picture => await PictureAsync(version, file, body, length, ct),
            VersionFileKinds.Build => await BuildAsync(version, body, length, ct),
            _ => throw new RuleException(400, "Use an artifact archive or listing artwork.")
        };
        if (await sender.Send(new AttachVersionFileCommand(version.Id, index, id), CancellationToken.None) is { } changed)
            return changed;
        // The same file came twice at once. A build stays as an inactive release.
        if (file.Kind == VersionFileKinds.Picture)
            await sender.Send(new DeleteWorkMediaCommand(version.Subject, version.WorkspaceId, version.WorkId, id), CancellationToken.None);
        throw Received();
    }

    private static RuleException Received() => new(409, "This file has arrived already.");

    private async Task<Guid> PictureAsync(PendingVersion version, VersionFile file, Stream body, long? length, CancellationToken ct)
    {
        if (length > WorkMediaLimits.MaxBytes) throw TooLarge();
        using var content = new MemoryStream();
        var chunk = new byte[64 * 1024];
        while (await body.ReadAsync(chunk, ct) is > 0 and var read)
        {
            if (content.Length + read > WorkMediaLimits.MaxBytes) throw TooLarge();
            content.Write(chunk, 0, read);
        }
        // Artwork is part of the listing as soon as it is ready. The pictures of a version go with a version that never became one.
        var result = await sender.Send(new UploadWorkMediaCommand(version.Subject, version.WorkspaceId, version.WorkId,
            file.Role ?? "illustration", file.AltText, file.Caption, content.ToArray(), version.Plan.DraftOnly,
            version.Plan.Artwork ? null : version.Id), ct);
        return result.Outcome == MediaOutcome.Ok ? result.Value!.Id : throw ApiProblems.Of(WorkMediaEndpoints.Problem(result));

        static ProblemException TooLarge() => ApiProblems.Of(WorkMediaEndpoints.TooLarge());
    }

    private async Task<Guid> BuildAsync(PendingVersion version, Stream body, long? length, CancellationToken ct)
    {
        if (!limits.TryUpload("sub:" + version.Subject)) throw new RateLimitedException(TimeSpan.FromMinutes(1));
        var result = await sender.Send(new UploadPackageCommand(version.Subject, version.WorkspaceId, version.WorkId, length,
            "application/zip", body, version.Plan.Version, ReleaseSchema: WorkPackageManifest.ArtifactSchemaVersion), ct);
        return result.Outcome == StudioOutcome.Ok ? result.Value!.Id : throw ApiProblems.Of(StudioProblems.For(result.Outcome));
    }
}
