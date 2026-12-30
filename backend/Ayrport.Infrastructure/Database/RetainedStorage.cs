using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// What a workspace's <c>retained_bytes_mb</c> limit counts, everywhere it is checked or shown: every byte Ayrport
/// stores for the workspace's games, including release files, gamelet documents, native editions, tracks, clips, WebP renditions,
/// drafts with their files and private workspace assets. A release or image being deleted keeps counting until the cleanup workers have removed its files (and with them its
/// file or rendition rows), so the count always matches what storage holds. Uploaded ZIPs and processor outputs are
/// transient and don't count.
/// </summary>
public static class RetainedStorage
{
    public static async Task<long> UsedBytesAsync(AyrportDbContext db, string workspaceId, CancellationToken ct)
    {
        var games = db.Games.Where(g => g.WorkspaceId == workspaceId).Select(g => g.Id);
        var releases = await (from file in db.ReleaseFiles.AsNoTracking()
                              join release in db.GameReleases.AsNoTracking() on file.ReleaseId equals release.Id
                              where games.Contains(release.GameId)
                              select (long?)file.Bytes).SumAsync(ct) ?? 0;
        var native = await db.GameReleases.AsNoTracking().Where(r => games.Contains(r.GameId))
            .SumAsync(r => (long?)r.NativeBytes, ct) ?? 0;
        var media = await (from rendition in db.GameMediaRenditions.AsNoTracking()
                           join item in db.GameMedia.AsNoTracking() on rendition.MediaId equals item.Id
                           where games.Contains(item.GameId!.Value)
                           select (long?)rendition.Bytes).SumAsync(ct) ?? 0;
        var audio = await db.AudioAssets.AsNoTracking().Where(a => games.Contains(a.GameId))
            .SumAsync(a => (long?)(a.Bytes + a.ClipBytes), ct) ?? 0;
        var drafts = await db.WorkDrafts.AsNoTracking().Where(d => games.Contains(d.GameId)).SumAsync(d => (long?)d.Bytes, ct) ?? 0;
        var draftFiles = await db.WorkDraftFiles.AsNoTracking().Where(f => games.Contains(f.GameId))
            .SumAsync(f => (long?)f.Bytes, ct) ?? 0;
        var sources = await db.ProjectSources.AsNoTracking().Where(s => games.Contains(s.GameId))
            .SumAsync(s => (long?)s.Bytes, ct) ?? 0;
        var assets = await db.WorkspaceBlobs.Where(b => b.WorkspaceId == workspaceId)
            .SumAsync(b => (long?)b.Bytes, ct) ?? 0;
        return releases + native + media + audio + drafts + draftFiles + sources + assets +
            await MediaJob.RetainedBytesAsync(db, workspaceId, ct);
    }

    /// <summary>
    /// Whether <paramref name="additionalBytes"/> more fit under <paramref name="limitMb"/> (null: unlimited). Callers
    /// that then store the bytes hold <see cref="WorkspaceQuotaLock"/> from this check until they commit.
    /// </summary>
    public static async Task<bool> FitsAsync(AyrportDbContext db, string workspaceId, long additionalBytes,
        int? limitMb, CancellationToken ct)
    {
        if (limitMb is null) return true;
        var limit = (long)limitMb.Value * 1024 * 1024;
        return additionalBytes >= 0 && additionalBytes <= limit - await UsedBytesAsync(db, workspaceId, ct);
    }
}
