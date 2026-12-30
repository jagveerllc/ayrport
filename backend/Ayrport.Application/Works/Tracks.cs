using System.Data;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Works;

public sealed record NewTrack(Guid Id, Guid GameId, string Format, Guid? ClipId, int? ClipStartSeconds,
    int? ClipDurationSeconds, DateTimeOffset CreatedAt, string WorkspaceId, Guid[]? AssetVersionIds);

/// <summary>A recording as its editors follow it: <c>Uploading</c>, <c>Pending</c>, <c>Processing</c>, <c>Ready</c> or
/// <c>Failed</c>, with a <see cref="TrackErrors"/> code.</summary>
public sealed record TrackStatus(Guid Id, string Status, string? ErrorCode, int DurationSeconds, int[] Waveform, Guid? ClipAudioId,
    int? ClipStartSeconds, int? ClipDurationSeconds);

/// <summary>Why a recording couldn't be used, as the Studio explains it.</summary>
public static class TrackErrors
{
    /// <summary>It can't be read as one MP3 or PCM WAV stream of up to 15 minutes, or its excerpt ends after it.</summary>
    public const string Invalid = "invalid-audio";

    /// <summary>The workspace's storage allowance is used up.</summary>
    public const string Quota = PackageRejections.RetainedQuotaExceeded;

    /// <summary>Something else. Uploading it again may work.</summary>
    public const string Failed = PackageRejections.ProcessingFailed;
}

/// <summary>The rows of a work's recordings.</summary>
public interface ITrackStore
{
    /// <summary>
    /// Locks the workspace's quota and the work's row until the current transaction ends, and reads the row; null for
    /// anything but a track of this workspace.
    /// </summary>
    Task<IEditableGame?> LockAsync(string workspaceId, Guid gameId, CancellationToken ct = default);

    /// <summary>A recording of the work is still being uploaded or processed.</summary>
    Task<bool> IsBusyAsync(Guid gameId, CancellationToken ct = default);

    /// <summary>Pin the selected source versions under the workspace lock, or refuse an unavailable source.</summary>
    Task<bool> TryAddAsync(NewTrack track, CancellationToken ct = default);

    /// <summary>
    /// The uploaded recording may be processed; false when its work may no longer be edited (or the upload was given
    /// up meanwhile).
    /// </summary>
    Task<bool> SubmitAsync(Guid trackId, bool draftOnly, CancellationToken ct = default);

    /// <summary>Notes a sample that is about to be stored: <see cref="FinishSampleAsync"/> says when it is.</summary>
    Task AddSampleAsync(Guid gameId, Guid audioId, TrackSample sample, long bytes, DateTimeOffset at, CancellationToken ct = default);

    Task FinishSampleAsync(Guid clipId, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>Gives up an upload that didn't finish, so the editor can try again at once.</summary>
    Task AbandonAsync(Guid trackId, DateTimeOffset at, CancellationToken ct = default);

    Task<TrackStatus?> StatusAsync(string workspaceId, Guid gameId, Guid trackId, CancellationToken ct = default);

    /// <summary>The bytes of a title's ready recording, or of the clip of one; 0 when there's none.</summary>
    Task<long> BytesAsync(Guid gameId, Guid audioId, CancellationToken ct = default);
}

/// <summary>A sample of a ready recording: which part it is.</summary>
public sealed record TrackSample(Guid ClipAudioId, int StartSeconds, int DurationSeconds);

public enum TrackSave { Saved, Empty, TooLarge }

/// <summary>Where an uploaded recording waits for the processor.</summary>
public interface ITrackFiles
{
    /// <summary>Recordings can be stored here.</summary>
    bool Enabled { get; }

    /// <summary>Recordings can be stored and processed here.</summary>
    bool Accepts { get; }

    /// <summary>Streams the upload to storage, up to <paramref name="maxBytes"/>, without a copy on the server's disk.</summary>
    Task<TrackSave> SaveUploadAsync(Guid trackId, Stream upload, long maxBytes, CancellationToken ct = default);

    Task DeleteTemporaryAsync(Guid trackId, CancellationToken ct = default);

    /// <summary>A part of a stored recording as an MP3 of its own; null when the recording ends before it does.</summary>
    Task<byte[]?> CutAsync(Guid trackId, long bytes, int startSeconds, int durationSeconds, CancellationToken ct = default);

    Task SaveTrackAsync(Guid id, byte[] mp3, CancellationToken ct = default);
}

public enum TrackOutcome
{
    Ok, NotFound, PublisherOffline, PublishedGameEditForbidden, InvalidClip, UnknownFormat, Empty, TooLarge, Busy, StorageFull
}

public sealed record UploadedTrack(Guid Id, Guid? ClipAudioId);

public sealed record TrackResult(TrackOutcome Outcome, UploadedTrack? Value = null)
{
    public static implicit operator TrackResult(TrackOutcome outcome) => new(outcome);
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/games/{gameId}/audio</c>: an MP3 or WAV recording for a track, with the part
/// that Explore may play. The processor re-encodes it; players never get the upload itself.
/// </summary>
public sealed record UploadTrackCommand(string? Subject, string WorkspaceId, Guid GameId, string? ContentType,
    long? ContentLength, Stream Upload, int? ClipStartSeconds, int? ClipDurationSeconds, bool DraftOnly = false,
    Guid[]? AssetVersionIds = null)
    : IRequest<TrackResult>;

public sealed class UploadTrackCommandHandler(IStudioGameStore games, ITrackStore tracks, ITrackFiles files,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, CatalogOptions catalog,
    IUnitOfWork unitOfWork, TimeProvider clock) : IRequestHandler<UploadTrackCommand, TrackResult>
{
    public async Task<TrackResult> Handle(UploadTrackCommand request, CancellationToken cancellationToken)
    {
        if (!catalog.Enabled(PublicationKinds.Track) || !files.Accepts) return TrackOutcome.NotFound;
        switch (await StudioAccess.CanPublishAsync(memberships, entitlements, clock, request.WorkspaceId,
            request.Subject, cancellationToken))
        {
            case AccessDecision.Allowed: break;
            case AccessDecision.PublisherOffline: return TrackOutcome.PublisherOffline;
            default: return TrackOutcome.NotFound;
        }
        var game = await games.FindAsync(request.GameId, edit: false, cancellationToken);
        if (Refusal(game, request) is { } refused) return refused;
        var (start, duration) = (request.ClipStartSeconds, request.ClipDurationSeconds);
        if (start.HasValue != duration.HasValue ||
            start.HasValue && !AudioArtifact.ValidClip(start.Value, duration!.Value)) return TrackOutcome.InvalidClip;
        if (request.ContentLength == 0) return TrackOutcome.Empty;
        if (Format(request.ContentType) is not { } format) return TrackOutcome.UnknownFormat;
        var limits = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
        var maxBytes = Math.Min(AudioArtifact.MaxInputBytes, (limits?.Limit("upload_bytes_mb") ?? 96) * 1024L * 1024);
        if (request.ContentLength > maxBytes) return TrackOutcome.TooLarge;

        // The row comes first, so a second upload is refused while this one is on its way. No lock is held while the
        // client sends.
        var track = new NewTrack(Guid.NewGuid(), request.GameId, format, start.HasValue ? Guid.NewGuid() : null,
            start, duration, clock.GetUtcNow(), request.WorkspaceId, request.AssetVersionIds);
        await using (var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken))
        {
            var current = await tracks.LockAsync(request.WorkspaceId, request.GameId, cancellationToken);
            if (Refusal(current, request) is { } changed) return changed;
            if (await tracks.IsBusyAsync(request.GameId, cancellationToken)) return TrackOutcome.Busy;
            if (!await tracks.TryAddAsync(track, cancellationToken)) return TrackOutcome.NotFound;
            await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        }
        TrackSave saved;
        try
        {
            saved = await files.SaveUploadAsync(track.Id, request.Upload, maxBytes, cancellationToken);
        }
        catch
        {
            // Also when the client went away: the next attempt needn't wait for the cleanup of abandoned uploads.
            await tracks.AbandonAsync(track.Id, clock.GetUtcNow(), CancellationToken.None);
            throw;
        }
        // Sending can take minutes: a work that was published, hidden or deleted meanwhile is refused.
        if (saved == TrackSave.Saved && (request.AssetVersionIds is not { Length: > 0 } ||
                await StudioAccess.CanPublishAsync(memberships, entitlements, clock, request.WorkspaceId, request.Subject,
                    CancellationToken.None) == AccessDecision.Allowed) &&
            await tracks.SubmitAsync(track.Id, request.DraftOnly, CancellationToken.None))
            return new TrackResult(TrackOutcome.Ok, new UploadedTrack(track.Id, track.ClipId));
        await tracks.AbandonAsync(track.Id, clock.GetUtcNow(), CancellationToken.None);
        await files.DeleteTemporaryAsync(track.Id, CancellationToken.None);
        return saved switch
        {
            TrackSave.Empty => TrackOutcome.Empty,
            TrackSave.TooLarge => TrackOutcome.TooLarge,
            _ => TrackOutcome.NotFound
        };
    }

    private static TrackResult? Refusal(IEditableGame? game, UploadTrackCommand request) =>
        game is null || game.WorkspaceId != request.WorkspaceId || game.Kind != PublicationKinds.Track ||
        game.IsHidden ? TrackOutcome.NotFound :
        game.IsPublished && request.DraftOnly ? TrackOutcome.PublishedGameEditForbidden : null;

    private static string? Format(string? contentType) =>
        contentType?.Split(';')[0].Trim().ToLowerInvariant() switch
        {
            "audio/mpeg" or "audio/mp3" => "mp3",
            "audio/wav" or "audio/x-wav" or "audio/wave" => "wav",
            _ => null
        };
}

public sealed record SampleResult(TrackOutcome Outcome, TrackSample? Value = null)
{
    public static implicit operator SampleResult(TrackOutcome outcome) => new(outcome);
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/games/{gameId}/audio/{audioId}/clips</c>: cuts the part that people may play for
/// free from a recording that is ready. The stored stream is Ayrport's own, so its frames are copied as they are.
/// </summary>
public sealed record CutSampleCommand(string? Subject, string WorkspaceId, Guid GameId, Guid AudioId, int StartSeconds,
    int DurationSeconds, bool DraftOnly = false) : IRequest<SampleResult>;

public sealed class CutSampleCommandHandler(ITrackStore tracks, ITrackFiles files, IEditionStore editions,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, CatalogOptions catalog, IUnitOfWork unitOfWork,
    TimeProvider clock) : IRequestHandler<CutSampleCommand, SampleResult>
{
    public async Task<SampleResult> Handle(CutSampleCommand request, CancellationToken cancellationToken)
    {
        if (!catalog.Enabled(PublicationKinds.Track) || !files.Accepts) return TrackOutcome.NotFound;
        switch (await StudioAccess.CanPublishAsync(memberships, entitlements, clock, request.WorkspaceId,
            request.Subject, cancellationToken))
        {
            case AccessDecision.Allowed: break;
            case AccessDecision.PublisherOffline: return TrackOutcome.PublisherOffline;
            default: return TrackOutcome.NotFound;
        }
        var recording = await tracks.StatusAsync(request.WorkspaceId, request.GameId, request.AudioId, cancellationToken);
        if (recording is null or { Status: "Failed" or "Deleting" }) return TrackOutcome.NotFound;
        if (recording.Status != "Ready") return TrackOutcome.Busy;
        if (!AudioArtifact.ValidClip(request.StartSeconds, request.DurationSeconds)) return TrackOutcome.InvalidClip;
        var bytes = await tracks.BytesAsync(request.GameId, request.AudioId, cancellationToken);
        if (await files.CutAsync(request.AudioId, bytes, request.StartSeconds, request.DurationSeconds, cancellationToken)
            is not { } mp3) return TrackOutcome.InvalidClip;

        var limits = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
        var sample = new TrackSample(Guid.NewGuid(), request.StartSeconds, request.DurationSeconds);
        await using (var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken))
        {
            var game = await tracks.LockAsync(request.WorkspaceId, request.GameId, cancellationToken);
            if (game is null || game.IsHidden) return TrackOutcome.NotFound;
            if (game.IsPublished && request.DraftOnly) return TrackOutcome.PublishedGameEditForbidden;
            if (!await editions.FitsAsync(request.WorkspaceId, mp3.Length, limits?.Limit("retained_bytes_mb"),
                cancellationToken)) return TrackOutcome.StorageFull;
            await tracks.AddSampleAsync(request.GameId, request.AudioId, sample, mp3.Length, clock.GetUtcNow(), cancellationToken);
            await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        }
        try { await files.SaveTrackAsync(sample.ClipAudioId, mp3, cancellationToken); }
        catch
        {
            await tracks.AbandonAsync(sample.ClipAudioId, clock.GetUtcNow(), CancellationToken.None);
            throw;
        }
        await tracks.FinishSampleAsync(sample.ClipAudioId, clock.GetUtcNow(), CancellationToken.None);
        return new SampleResult(TrackOutcome.Ok, sample);
    }
}

/// <summary><c>GET /api/workspaces/{workspaceId}/games/{gameId}/audio/{audioId}</c>, for the work's editors.</summary>
public sealed record GetTrackStatusQuery(string? Subject, string WorkspaceId, Guid GameId, Guid TrackId)
    : IRequest<TrackStatus?>;

public sealed class GetTrackStatusQueryHandler(ITrackStore tracks, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, CatalogOptions catalog, TimeProvider clock)
    : IRequestHandler<GetTrackStatusQuery, TrackStatus?>
{
    public async Task<TrackStatus?> Handle(GetTrackStatusQuery request, CancellationToken cancellationToken) =>
        catalog.Enabled(PublicationKinds.Track) &&
        await StudioAccess.CanPublishAsync(memberships, entitlements, clock, request.WorkspaceId, request.Subject,
            cancellationToken) == AccessDecision.Allowed
            ? await tracks.StatusAsync(request.WorkspaceId, request.GameId, request.TrackId, cancellationToken) : null;
}

public sealed record OpenTrack(string WorkspaceId, long Bytes, int? DeliveryLimitMb);

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/games/{gameId}/audio/{audioId}/stream</c>: a recording or a sample as its editors
/// hear it, also before a version has it. It counts as a download like any other.
/// </summary>
public sealed record OpenStudioTrackQuery(string? Subject, string WorkspaceId, Guid GameId, Guid AudioId)
    : IRequest<OpenTrack?>;

public sealed class OpenStudioTrackQueryHandler(IStudioGameStore games, ITrackStore tracks, ITrackFiles files,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, CatalogOptions catalog, TimeProvider clock)
    : IRequestHandler<OpenStudioTrackQuery, OpenTrack?>
{
    public async Task<OpenTrack?> Handle(OpenStudioTrackQuery request, CancellationToken cancellationToken)
    {
        if (!catalog.Enabled(PublicationKinds.Track) || !files.Enabled ||
            await StudioAccess.CanPublishAsync(memberships, entitlements, clock, request.WorkspaceId, request.Subject,
                cancellationToken) != AccessDecision.Allowed) return null;
        var game = await games.FindAsync(request.GameId, edit: false, cancellationToken);
        if (game is null or { IsHidden: true } || game.WorkspaceId != request.WorkspaceId) return null;
        var bytes = await tracks.BytesAsync(request.GameId, request.AudioId, cancellationToken);
        var limits = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
        return bytes > 0 ? new OpenTrack(request.WorkspaceId, bytes, limits?.DeliveryLimitMb) : null;
    }
}

/// <summary>
/// <c>GET|HEAD /api/works/{gameId}/audio/{audioId}</c>: the edition's recording or its clip. The endpoint reserves the
/// traffic range by range, so seeking or stopping never charges the rest of a song.
/// </summary>
public sealed record OpenTrackQuery(WorkRequest Work, Guid AudioId) : IRequest<WorkReadResult<OpenTrack>>;

public sealed class OpenTrackQueryHandler(WorkReader reader, ITrackStore tracks, ITrackFiles files)
    : IRequestHandler<OpenTrackQuery, WorkReadResult<OpenTrack>>
{
    public async Task<WorkReadResult<OpenTrack>> Handle(OpenTrackQuery request, CancellationToken cancellationToken)
    {
        var read = await reader.OpenAsync(request.Work, cancellationToken);
        if (read.Value is not { } work) return read.Outcome;
        // The edition of a paid track that isn't bought yet names only its sample.
        if (!files.Enabled || work.Game.Kind != PublicationKinds.Track ||
            work.Edition.AudioId != request.AudioId && work.Edition.ClipAudioId != request.AudioId) return WorkReadOutcome.NotFound;
        var bytes = await tracks.BytesAsync(request.Work.GameId, request.AudioId, cancellationToken);
        return bytes > 0
            ? new WorkReadResult<OpenTrack>(WorkReadOutcome.Ok,
                new OpenTrack(work.Game.Access.WorkspaceId, bytes, work.DeliveryLimitMb))
            : WorkReadOutcome.NotFound;
    }
}
