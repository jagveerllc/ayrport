using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// What a workspace's <c>retained_bytes_mb</c> limit counts, everywhere it is checked or shown: the files of its versions, uploaded
/// files that are kept for their source part, renditions of pictures, drafts with their files and private workspace assets. What is
/// being deleted keeps counting until the cleanup workers have removed its files. Uploads and processor outputs are transient and
/// don't count, and neither do the smaller copies that Ayrport makes to send a version: the packed file and compressed files.
/// </summary>
public static class RetainedStorage
{
    public static async Task<long> UsedBytesAsync(AyrportDbContext db, string workspaceId, CancellationToken ct)
    {
        var works = db.Works.Where(g => g.WorkspaceId == workspaceId).Select(g => g.Id);
        var releases = await (from file in db.ReleaseFiles.AsNoTracking()
                              join release in db.WorkReleases.AsNoTracking() on file.ReleaseId equals release.Id
                              where works.Contains(release.WorkId)
                              select (long?)file.Bytes).SumAsync(ct) ?? 0;
        // A version's parts that nobody plays, which come back when its editors download it.
        releases += await db.WorkReleases.AsNoTracking().Where(r => works.Contains(r.WorkId) && r.SourceBytes > 0 &&
            db.ReleaseFiles.Any(f => f.ReleaseId == r.Id)).SumAsync(r => (long?)r.SourceBytes, ct) ?? 0;
        var media = await (from rendition in db.WorkMediaRenditions.AsNoTracking()
                           join item in db.WorkMedia.AsNoTracking() on rendition.MediaId equals item.Id
                           where works.Contains(item.WorkId!.Value)
                           select (long?)rendition.Bytes).SumAsync(ct) ?? 0;
        var drafts = await db.WorkDrafts.AsNoTracking().Where(d => works.Contains(d.WorkId)).SumAsync(d => (long?)d.Bytes, ct) ?? 0;
        var draftFiles = await db.WorkDraftFiles.AsNoTracking().Where(f => works.Contains(f.WorkId))
            .SumAsync(f => (long?)f.Bytes, ct) ?? 0;
        var sources = await db.ProjectSources.AsNoTracking().Where(s => works.Contains(s.WorkId))
            .SumAsync(s => (long?)s.Bytes, ct) ?? 0;
        var assets = await db.WorkspaceBlobs.Where(b => b.WorkspaceId == workspaceId)
            .SumAsync(b => (long?)b.Bytes, ct) ?? 0;
        return releases + media + drafts + draftFiles + sources + assets +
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
