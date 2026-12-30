using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Works;

public sealed class TrackStore(AyrportDbContext db) : ITrackStore
{
    public async Task<IEditableGame?> LockAsync(string workspaceId, Guid gameId, CancellationToken ct = default)
    {
        await WorkspaceQuotaLock.AcquireAsync(db, workspaceId, ct);
        var game = await db.Games.FromSqlInterpolated(
                $"SELECT *, xmin FROM \"Games\" WHERE \"Id\" = {gameId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        return game is { RetiredAt: null, Kind: PublicationKinds.Track } && game.WorkspaceId == workspaceId ? game : null;
    }

    public Task<bool> IsBusyAsync(Guid gameId, CancellationToken ct = default) =>
        db.AudioAssets.AnyAsync(a => a.GameId == gameId && a.CompletedAt == null, ct);

    public async Task<bool> TryAddAsync(NewTrack track, CancellationToken ct = default)
    {
        Guid[] sources = [.. (track.AssetVersionIds ?? []).Distinct()];
        if (!await WorkspaceAsset.SourcesAvailableAsync(db, track.WorkspaceId, sources, "audio", "sound", ct))
            return false;
        db.AudioAssets.Add(new AudioAsset
        {
            Id = track.Id, GameId = track.GameId, Format = track.Format, Status = "Uploading",
            ClipAudioId = track.ClipId, ClipStartSeconds = track.ClipStartSeconds,
            ClipDurationSeconds = track.ClipDurationSeconds, CreatedAt = track.CreatedAt
        });
        foreach (var source in sources)
            db.Set<AudioAssetOrigin>().Add(new AudioAssetOrigin { AudioId = track.Id, VersionId = source });
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> SubmitAsync(Guid trackId, bool draftOnly, CancellationToken ct = default) =>
        await db.AudioAssets.Where(a => a.Id == trackId && a.Status == "Uploading" && db.Games.Any(g =>
                g.Id == a.GameId && g.RetiredAt == null && g.HiddenAt == null && (!draftOnly || !g.IsPublished)))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.Status, "Pending"), ct) == 1;

    public Task AddSampleAsync(Guid gameId, Guid audioId, TrackSample sample, long bytes, DateTimeOffset at,
        CancellationToken ct = default)
    {
        db.AudioAssets.Add(new AudioAsset
        {
            Id = sample.ClipAudioId, GameId = gameId, SourceAudioId = audioId, Format = "mp3", Status = "Uploading",
            ClipStartSeconds = sample.StartSeconds, ClipDurationSeconds = sample.DurationSeconds,
            DurationSeconds = sample.DurationSeconds, Bytes = bytes, CreatedAt = at
        });
        return db.SaveChangesAsync(ct);
    }

    public Task FinishSampleAsync(Guid clipId, DateTimeOffset at, CancellationToken ct = default) =>
        db.AudioAssets.Where(a => a.Id == clipId && a.Status == "Uploading").ExecuteUpdateAsync(set => set
            .SetProperty(a => a.Status, "Ready").SetProperty(a => a.CompletedAt, at).SetProperty(a => a.CleanedAt, at), ct);

    public Task AbandonAsync(Guid trackId, DateTimeOffset at, CancellationToken ct = default) =>
        db.AudioAssets.Where(a => a.Id == trackId && a.Status == "Uploading").ExecuteUpdateAsync(set => set
            .SetProperty(a => a.Status, "Failed").SetProperty(a => a.ErrorCode, TrackErrors.Failed)
            .SetProperty(a => a.CompletedAt, at), ct);

    public Task<TrackStatus?> StatusAsync(string workspaceId, Guid gameId, Guid trackId, CancellationToken ct = default) =>
        db.AudioAssets.AsNoTracking().Where(a => a.GameId == gameId && a.Id == trackId && a.SourceAudioId == null && db.Games.Any(g =>
                g.Id == gameId && g.WorkspaceId == workspaceId && g.RetiredAt == null &&
                g.Kind == PublicationKinds.Track && g.HiddenAt == null))
            .Select(a => new TrackStatus(a.Id, a.Status, a.ErrorCode, a.DurationSeconds, a.Waveform, a.ClipAudioId,
                a.ClipStartSeconds, a.ClipDurationSeconds)).SingleOrDefaultAsync(ct);

    public Task<long> BytesAsync(Guid gameId, Guid audioId, CancellationToken ct = default) =>
        db.AudioAssets.AsNoTracking().Where(a => a.GameId == gameId && a.Status == "Ready" &&
                (a.Id == audioId || a.ClipAudioId == audioId))
            .Select(a => a.Id == audioId ? a.Bytes : a.ClipBytes).SingleOrDefaultAsync(ct);
}
