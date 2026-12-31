using System.Text.Json;
using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Works' rows for the studio and moderation routes (<see cref="IStudioWorkStore"/>).</summary>
public sealed class StudioWorkStore(AyrportDbContext db, TitleReader reader) : IStudioWorkStore
{
    public async Task<IEditableWork?> FindAsync(Guid workId, bool edit, CancellationToken ct = default)
    {
        var titles = reader.Titles(db);
        var row = await (edit ? titles : titles.AsNoTracking()).Where(g => g.Id == workId && g.RetiredAt == null)
            .Select(g => new
            {
                Work = g,
                Credit = db.RemixCopies.Where(c => c.WorkId == g.Id).Select(c => c.Credit).FirstOrDefault(),
                Offered = db.RemixGrants.Any(r => r.SourceWorkId == g.Id && r.WithdrawnAt == null)
            }).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        row.Work.RemixCredit = row.Credit;
        row.Work.HasRemixGrant = row.Offered;
        return row.Work;
    }

    public void Touch(IEditableWork work, DateTimeOffset now)
    {
        work.UpdatedAt = now;
        db.Entry((WorkRecord)work).Property(g => g.UpdatedAt).IsModified = true;
    }

    public async Task<int> CountPublishedUnderQuotaLockAsync(string workspaceId, CancellationToken ct = default)
    {
        await WorkspaceQuotaLock.AcquireAsync(db, workspaceId, ct);
        return await db.Works.CountAsync(g => g.WorkspaceId == workspaceId && g.IsPublished, ct);
    }
}

/// <summary>A title's versions (<see cref="IWorkReleaseStore"/>).</summary>
public sealed class WorkReleaseStore(AyrportDbContext db) : IWorkReleaseStore
{
    public async Task<IEditableRelease?> FindReleaseAsync(Guid workId, Guid releaseId, bool validatedOnly, bool edit,
        CancellationToken ct = default) =>
        await (edit ? db.WorkReleases : db.WorkReleases.AsNoTracking()).SingleOrDefaultAsync(r =>
            r.Id == releaseId && r.WorkId == workId && (!validatedOnly || r.IsValidated), ct);

    public async Task<IReadOnlyList<IEditableRelease>> ListValidatedReleasesAsync(Guid workId,
        CancellationToken ct = default, int offset = 0, int limit = int.MaxValue) =>
        await db.WorkReleases.AsNoTracking()
            .Where(r => r.WorkId == workId && r.IsValidated)
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id).Skip(offset).Take(limit).ToListAsync(ct);

    public async Task<StoredVersion?> ReadAsync(Guid workId, Guid? releaseId, CancellationToken ct = default) =>
        await db.WorkReleases.AsNoTracking()
            .Where(r => r.WorkId == workId && r.IsValidated && (releaseId == null || r.Id == releaseId))
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => new { r.Id, r.ContentsJson }).FirstOrDefaultAsync(ct)
            is { ContentsJson: { } list } release
            ? new(release.Id, JsonElement.Parse(list), await db.ReleaseFiles.AsNoTracking().Where(f => f.ReleaseId == release.Id)
                .OrderBy(f => f.Path).Select(f => new ReleaseFile(f.Path, f.Bytes, f.Sha256, f.Type, f.IsOpen)).ToListAsync(ct)) : null;

    public async Task<IReadOnlyDictionary<Guid, long>> ReleaseSizesAsync(IReadOnlyCollection<Guid> releaseIds,
        CancellationToken ct = default) =>
        await db.ReleaseFiles.AsNoTracking()
            .Where(f => releaseIds.Contains(f.ReleaseId))
            .GroupBy(f => f.ReleaseId)
            .Select(group => new { ReleaseId = group.Key, Bytes = group.Sum(f => f.Bytes) })
            .ToDictionaryAsync(x => x.ReleaseId, x => x.Bytes, ct);

    public async Task<bool> ClaimReleaseAsync(Guid workId, Guid releaseId, CancellationToken ct = default) =>
        await db.WorkReleases.Where(r => r.Id == releaseId && r.WorkId == workId && r.IsValidated)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.InactiveSince, (DateTimeOffset?)null), ct) == 1;

    public async Task ShowPreviewsAsync(Guid workId, Guid releaseId, IReadOnlyList<WorkPreview> previews, CancellationToken ct = default)
    {
        var before = await db.Previews.Where(p => p.WorkId == workId).ToDictionaryAsync(p => p.Name, StringComparer.Ordinal, ct);
        foreach (var preview in previews)
        {
            if (before.GetValueOrDefault(preview.Id) is not { } row)
                db.Previews.Add(row = new PreviewRecord { Id = Guid.CreateVersion7(), WorkId = workId, Name = preview.Id, Mode = preview.Mode });
            row.ReleaseId = releaseId;
            row.Mode = preview.Mode;
            row.NamesFiles = preview.Files is not null;
        }
        await db.SaveChangesAsync(ct);
    }

    public Task DeactivateAsync(Guid releaseId, DateTimeOffset now, CancellationToken ct = default) =>
        ReleaseActivity.DeactivateAsync(db, releaseId, now, ct);
}
