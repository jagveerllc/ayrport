using System.Text.Json;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Ayrport.Domain.Media;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Works;

/// <summary>All changes to active versions and shared objects use the same workspace lock as retained quota.</summary>
public sealed class WorkspaceAssetStore(AyrportDbContext db) : IWorkspaceAssetStore
{
    private IQueryable<WorkspaceAsset> Saved(string workspace) =>
        db.WorkspaceAssets.AsNoTracking().Where(a => a.WorkspaceId == workspace && a.ExpiresAt == null);

    public Task LockAsync(string workspaceId, CancellationToken ct) => WorkspaceQuotaLock.AcquireAsync(db, workspaceId, ct);

    public Task<bool> NarrationAvailableAsync(string workspaceId, JsonElement content, IReadOnlyList<string> files,
        CancellationToken ct) => NarrationOrigins.ValidAsync(db, workspaceId, content, files, ct);

    public async Task<AssetVersion[]> ListAsync(string workspaceId, CancellationToken ct)
    {
        var versions = await Saved(workspaceId).Include(a => a.Blob)
            .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Version).ThenBy(a => a.Id).ToArrayAsync(ct);
        var uses = versions.SelectMany(v => v.Dependencies.Select(id => (Source: id, User: v.Id)))
            .ToLookup(pin => pin.Source, pin => pin.User);
        var audio = versions.Where(v => v.Kind == "audio" && v.Blob.Stored).ToDictionary(v => v.Id, v => v.Blob.Sha256);
        var titles = await TitleUsesAsync(workspaceId, audio, ct);
        return versions.Select(v => View(v, [.. uses[v.Id]], [.. titles[v.Id]])).ToArray();
    }

    private sealed class Placement
    {
        public Guid VersionId { get; init; }
        public Guid MediaId { get; init; }
        public Guid GameId { get; init; }
        public bool Audio { get; init; }
        public bool IsLive { get; init; }
        public required string Title { get; init; }
        public bool IsPublished { get; init; }
        public Guid? ActiveReleaseId { get; init; }
    }

    // Both deletion and the private usage list follow the same retained copies. Uploads pin their
    // sources immediately. Failed uploads and masters marked for cleanup cannot become an edition.
    private IQueryable<Placement> RetainedOrigins(string workspaceId)
    {
        var artwork = from origin in db.Set<MediaAssetOrigin>()
                      join media in db.GameMedia on origin.MediaId equals media.Id
                      where media.GameId != null && media.Status != GameMediaStatus.Failed &&
                          (media.DeletedAt == null || media.IsLive)
                      select new { origin.VersionId, origin.MediaId, GameId = media.GameId!.Value, Audio = false, media.IsLive };
        var recordings = from origin in db.Set<AudioAssetOrigin>()
                         join audio in db.AudioAssets on origin.AudioId equals audio.Id
                         where audio.Status != "Failed" && audio.Status != "Deleting"
                         select new { origin.VersionId, MediaId = audio.Id, audio.GameId, Audio = true, IsLive = false };
        return from copy in artwork.Concat(recordings)
               join game in db.Games on copy.GameId equals game.Id
               where game.WorkspaceId == workspaceId && game.RetiredAt == null
               select new Placement
               {
                   VersionId = copy.VersionId, MediaId = copy.MediaId, GameId = copy.GameId,
                   Audio = copy.Audio, IsLive = copy.IsLive, Title = game.Title,
                   IsPublished = game.IsPublished, ActiveReleaseId = game.ActiveReleaseId
               };
    }

    private async Task<ILookup<Guid, AssetTitleUse>> TitleUsesAsync(string workspaceId, Dictionary<Guid, string> audio,
        CancellationToken ct)
    {
        var origins = await RetainedOrigins(workspaceId).ToListAsync(ct);
        var games = origins.Select(o => o.GameId).Distinct().ToArray();
        var links = await (from source in RetainedOrigins(workspaceId).Select(o => new { o.GameId, o.MediaId }).Distinct()
                           join release in db.GameReleases on source.GameId equals release.GameId
                           where release.IsValidated && release.NativeJson != null &&
                               release.NativeJson.Contains(source.MediaId.ToString())
                           orderby release.CreatedAt descending
                           select new { source.MediaId, release.Id }).ToListAsync(ct);
        var releases = links.ToLookup(r => r.MediaId, r => r.Id);
        var drafts = await MediaAssetOrigin.DraftsAsync(db, games, ct);
        var uses = await NarrationOrigins.UsesAsync(db, workspaceId, audio, ct);
        foreach (var o in origins)
            uses.Add((o.VersionId, new AssetTitleUse(
                o.GameId, o.Title, o.MediaId, drafts.Contains((o.GameId, o.MediaId, o.Audio)), [.. releases[o.MediaId]],
                o.IsPublished && (o.IsLive || o.ActiveReleaseId is { } id && releases[o.MediaId].Contains(id)))));
        return uses.ToLookup(u => u.VersionId, u => u.Use);
    }

    private static AssetVersion View(WorkspaceAsset asset, Guid[] uses, AssetTitleUse[] titles) =>
        new(asset.Id, asset.AssetId, asset.Version, asset.Name, asset.Rights, asset.Tags, asset.Kind,
            asset.ContentType, asset.Blob.Bytes, asset.Blob.Sha256, asset.CreatedAt, asset.Dependencies, uses, titles);

    public Task<AssetObject?> FindAsync(string workspaceId, Guid id, DateTimeOffset? pendingAt, CancellationToken ct)
    {
        var versions = pendingAt.HasValue
            ? db.WorkspaceAssets.Where(a => a.WorkspaceId == workspaceId && a.ExpiresAt > pendingAt)
            : Saved(workspaceId).Where(a => a.Blob.Stored);
        return versions.Where(a => a.Id == id)
            .Select(a => new AssetObject(a.BlobId, a.Blob.Bytes, a.Blob.Sha256, a.ContentType, a.Blob.Stored))
            .SingleOrDefaultAsync(ct);
    }

    public async Task<AssetResult<AssetReservation>> ReserveAsync(string workspaceId, AssetUpload upload,
        int? limitMb, DateTimeOffset now, CancellationToken ct)
    {
        // Bound the metadata returned by one library read even on installations without a byte limit.
        if (await db.WorkspaceAssets.CountAsync(a => a.WorkspaceId == workspaceId, ct) >= 2000)
            return AssetOutcome.Full;
        var saved = Saved(workspaceId);
        var assetId = Guid.NewGuid();
        var version = 1;
        if (upload.PreviousId is { } previousId)
        {
            var previous = await saved.SingleOrDefaultAsync(a => a.Id == previousId, ct);
            if (previous == null) return AssetOutcome.NotFound;
            if (previous.Kind != upload.Kind) return AssetOutcome.Invalid;
            assetId = previous.AssetId;
            version = previous.Version + 1;
        }
        Guid[] pins = [.. (upload.Dependencies ?? []).Distinct()];
        var check = await CheckReferencesAsync(workspaceId, assetId, version, pins, ct);
        if (check != AssetOutcome.Ok) return check;

        var blob = await db.WorkspaceBlobs.SingleOrDefaultAsync(
            b => b.WorkspaceId == workspaceId && b.Sha256 == upload.Sha256, ct);
        if (blob == null)
        {
            if (!await RetainedStorage.FitsAsync(db, workspaceId, upload.Bytes, limitMb, ct))
                return AssetOutcome.StorageFull;
            blob = new WorkspaceBlob
            {
                Id = Guid.NewGuid(), WorkspaceId = workspaceId, Sha256 = upload.Sha256, Bytes = upload.Bytes
            };
        }
        else if (blob.Bytes != upload.Bytes) return AssetOutcome.Invalid;
        // A cleanup crash can leave a charged row after the last reference and the physical object are gone.
        // Require a fresh write before reusing an unpinned row, even when its old digest matches.
        else if (blob.Stored && !await saved.AnyAsync(a => a.BlobId == blob.Id, ct)) blob.Stored = false;

        var asset = new WorkspaceAsset
        {
            Id = Guid.NewGuid(), AssetId = assetId, Version = version, WorkspaceId = workspaceId,
            Name = upload.Name.Trim(), Rights = upload.Rights.Trim(), Kind = upload.Kind, ContentType = upload.ContentType,
            Tags = [.. (upload.Tags ?? []).Select(tag => tag.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)],
            Dependencies = pins, Blob = blob, CreatedAt = now, ExpiresAt = now.AddMinutes(15)
        };
        db.WorkspaceAssets.Add(asset);
        await db.SaveChangesAsync(ct);
        return new(AssetOutcome.Ok, new AssetReservation(asset.Id));
    }

    private async Task<AssetOutcome> CheckReferencesAsync(string workspaceId, Guid assetId, int version,
        Guid[] pins, CancellationToken ct)
    {
        var saved = Saved(workspaceId);
        var latest = await saved.Where(a => a.AssetId == assetId).MaxAsync(a => (int?)a.Version, ct);
        if ((latest ?? 0) != version - 1) return AssetOutcome.Conflict;
        if (pins.Length == 0) return AssetOutcome.Ok;
        if (await saved.CountAsync(a => pins.Contains(a.Id), ct) != pins.Length) return AssetOutcome.NotFound;

        // History is deleted as a unit. Reject indirect cycles too, or two histories could pin each other forever.
        if (version == 1) return AssetOutcome.Ok;
        var graph = await saved.Select(a => new { a.Id, a.AssetId, a.Dependencies }).ToListAsync(ct);
        var owner = graph.ToDictionary(a => a.Id, a => a.AssetId);
        var histories = graph.ToLookup(a => a.AssetId);
        var visiting = new Stack<Guid>(pins);
        var seen = new HashSet<Guid>();
        while (visiting.TryPop(out var pin))
        {
            var source = owner[pin];
            if (source == assetId) return AssetOutcome.Invalid;
            if (!seen.Add(source)) continue;
            foreach (var dependency in histories[source].SelectMany(a => a.Dependencies)) visiting.Push(dependency);
        }
        return AssetOutcome.Ok;
    }

    public async Task<AssetResult<AssetVersion>> CompleteAsync(string workspaceId, Guid id, DateTimeOffset now,
        CancellationToken ct)
    {
        var pending = db.WorkspaceAssets.Where(a => a.WorkspaceId == workspaceId && a.Id == id && a.ExpiresAt > now);
        var asset = await pending.AsNoTracking().Include(a => a.Blob).SingleOrDefaultAsync(ct);
        if (asset == null) return AssetOutcome.NotFound;
        var check = await CheckReferencesAsync(workspaceId, asset.AssetId, asset.Version, asset.Dependencies, ct);
        if (check != AssetOutcome.Ok) return check;
        if (await pending.ExecuteUpdateAsync(set => set.SetProperty(a => a.ExpiresAt, (DateTimeOffset?)null)
                .SetProperty(a => a.CreatedAt, now), ct) != 1) return AssetOutcome.NotFound;
        await db.WorkspaceBlobs.Where(b => b.WorkspaceId == workspaceId && b.Id == asset.BlobId)
            .ExecuteUpdateAsync(set => set.SetProperty(b => b.Stored, true), ct);
        asset.CreatedAt = now;
        return new(AssetOutcome.Ok, View(asset, [], []));
    }

    public Task AbandonAsync(string workspaceId, Guid id, CancellationToken ct) =>
        db.WorkspaceAssets.Where(a => a.WorkspaceId == workspaceId && a.Id == id && a.ExpiresAt != null)
            .ExecuteDeleteAsync(ct);

    public async Task<AssetOutcome> DeleteAsync(string workspaceId, Guid assetId, Guid revision, CancellationToken ct)
    {
        var saved = Saved(workspaceId);
        var history = await saved.Where(a => a.AssetId == assetId).OrderByDescending(a => a.Version)
            .Select(a => new { a.Id, a.Kind, a.Blob.Sha256 }).ToArrayAsync(ct);
        if (history.Length == 0) return AssetOutcome.NotFound;
        if (history[0].Id != revision) return AssetOutcome.Conflict;
        var versions = history.Select(v => v.Id).ToArray();
        var audio = history.Where(v => v.Kind == "audio").ToDictionary(v => v.Id, v => v.Sha256);
        if (await saved.AnyAsync(a => a.Dependencies.Intersect(versions).Any(), ct) ||
            await RetainedOrigins(workspaceId).AnyAsync(o => versions.Contains(o.VersionId), ct) ||
            (await NarrationOrigins.UsesAsync(db, workspaceId, audio, ct)).Count > 0)
            return AssetOutcome.InUse;
        await db.WorkspaceAssets.Where(a => a.WorkspaceId == workspaceId && a.AssetId == assetId).ExecuteDeleteAsync(ct);
        return AssetOutcome.Ok;
    }
}
