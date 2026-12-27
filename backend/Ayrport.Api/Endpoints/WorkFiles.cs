using System.IO.Pipelines;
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
        var (id, clip) = file.Kind switch
        {
            WorkFileKinds.Picture => (await PictureAsync(work, file, body, length, ct), null),
            WorkFileKinds.Recording => await RecordingAsync(work, file, body, length, ct),
            _ => (await BuildAsync(work, body, length, ct), (Guid?)null)
        };
        if (await sender.Send(new AttachWorkFileCommand(work.Id, index, id, clip), CancellationToken.None) is { } changed)
            return changed;
        // The same file came twice at once. A build stays as another release, a recording goes after a day.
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

    private async Task<(Guid, Guid?)> RecordingAsync(PendingWork work, WorkFile file, Stream body, long? length,
        CancellationToken ct)
    {
        // The name and type that a browser or a chatbot gives a recording vary. Its first bytes don't.
        var reader = PipeReader.Create(body, new StreamPipeReaderOptions(leaveOpen: true));
        try
        {
            var start = (await reader.ReadAtLeastAsync(12, ct)).Buffer;
            var type = RecordingType(System.Buffers.BuffersExtensions.ToArray(start.Slice(0, Math.Min(12, start.Length))));
            if (start.IsEmpty) length = 0;
            reader.AdvanceTo(start.Start);
            var result = await sender.Send(new UploadTrackCommand(work.Subject, work.WorkspaceId, work.GameId, type, length,
                reader.AsStream(leaveOpen: true), file.ClipStartSeconds, file.ClipDurationSeconds, work.Plan.DraftOnly), ct);
            return result.Value is { } track ? (track.Id, track.ClipAudioId) : throw ApiProblems.Of(AudioEndpoints.Problem(result.Outcome));
        }
        finally { await reader.CompleteAsync(); }
    }

    /// <summary>RIFF with WAVE, an ID3 tag, or the first frame of an MP3; null for anything else.</summary>
    internal static string? RecordingType(ReadOnlySpan<byte> start) =>
        start.Length >= 12 && start[..4].SequenceEqual("RIFF"u8) && start[8..12].SequenceEqual("WAVE"u8) ? "audio/wav"
        : start.StartsWith("ID3"u8) || start.Length >= 2 && start[0] == 0xFF && (start[1] & 0xE6) == 0xE2 ? "audio/mpeg" : null;

    private async Task<Guid> BuildAsync(PendingWork work, Stream body, long? length, CancellationToken ct)
    {
        if (!limits.TryUpload("sub:" + work.Subject)) throw new RateLimitedException(TimeSpan.FromMinutes(1));
        var result = await sender.Send(new UploadPackageCommand(work.Subject, work.WorkspaceId, work.GameId, length,
            "application/zip", body, work.Plan.Version), ct);
        return result.Outcome == StudioOutcome.Ok ? result.Value!.Id : throw ApiProblems.Of(StudioProblems.For(result.Outcome));
    }
}
