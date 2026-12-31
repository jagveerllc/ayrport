using System.Security.Cryptography;
using System.Text;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Reports;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class TitleSelections(AyrportDbContext db) : ITitleSelections
{
    public async Task<IReadOnlyList<SelectionCandidate>> ListAsync(Guid? after, string query, bool? featured, int take, CancellationToken ct)
    {
        var rows = Candidates(db.Works, includeWithdrawals: query.Length == 0);
        if (featured is { } chosen) rows = rows.Where(g => g.IsFeatured == chosen);
        if (after is { } id) rows = rows.Where(g => g.Id.CompareTo(id) > 0);
        if (query.Length > 0)
        {
            var pattern = "%" + query.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%";
            rows = rows.Where(g => EF.Functions.ILike(g.LiveTitle, pattern, "!"));
        }
        var page = await Project(rows.OrderBy(g => g.Id).Take(take)).ToListAsync(ct);
        var releases = page.Where(row => row.ArtifactRelease != null).Select(row => row.ArtifactRelease!.Value).ToArray();
        if (releases.Length == 0) return page;
        var approved = await ArtifactEvidence.ApprovedAsync(db, releases, ct);
        return page.Select(row => row.ArtifactRelease is { } release
            ? row with { Evidence = ArtifactEvidence.Describe(release, row.Suitability, approved[release]) }
            : row).ToArray();
    }

    public async Task<IReadOnlyList<RelatedTitle>> RelatedAsync(Guid title, Guid? after, int take, CancellationToken ct)
    {
        var source = await db.RemixCopies.Where(c => c.WorkId == title).Select(c => (Guid?)c.SourceWorkId)
            .SingleOrDefaultAsync(ct) ?? title;
        var copies = db.RemixCopies.Where(c => c.SourceWorkId == source);
        if (after is { } cursor) copies = copies.Where(c => c.WorkId.CompareTo(cursor) > 0);
        return await (from copy in copies
                      join work in db.Works on copy.WorkId equals work.Id
                      where work.RetiredAt == null
                      orderby copy.WorkId
                      select new RelatedTitle(copy.WorkId, source, copy.ReleaseId, copy.Credit, work.HiddenAt != null))
            .Take(take).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RetiredTitle>> RetiredAsync(string product, Guid? title, RetiredTitle? after,
        int take, CancellationToken ct)
    {
        // A release withdrawal can be temporary. The product binding survives a price change to free or tips,
        // so Accounts must check for prior purchases even if CreatorSale is now false.
        var rows = db.Works.Where(g => g.CreatorProduct == product && g.FirstPublishedAt != null && g.RetiredAt != null);
        if (title is { } id) rows = rows.Where(g => g.Id == id);
        if (after != null) rows = rows.Where(g => g.RetiredAt < after.At ||
            g.RetiredAt == after.At && g.Id.CompareTo(after.Id) < 0);
        return await rows.OrderByDescending(g => g.RetiredAt).ThenByDescending(g => g.Id).Take(take)
            .Select(g => new RetiredTitle(g.Id, g.RetiredAt!.Value)).ToListAsync(ct);
    }

    public Task<SelectionCandidate?> LockTitleAsync(Guid id, CancellationToken ct)
    {
        var locked = db.Works.FromSqlInterpolated($"SELECT *, xmin FROM \"Works\" WHERE \"Id\" = {id} FOR NO KEY UPDATE");
        return Project(Candidates(locked, includeWithdrawals: true)).SingleOrDefaultAsync(ct);
    }

    // Do not let guessing a private ID make its existence visible through a revision conflict.
    private static IQueryable<WorkRecord> Candidates(IQueryable<WorkRecord> works, bool includeWithdrawals) =>
        works.AsNoTracking().Where(g => g.RetiredAt == null &&
            (includeWithdrawals && g.IsFeatured || g.IsPublished && g.HiddenAt == null &&
                g.Audience == WorkAudience.Public && g.LiveSuitability == ContentRating.General));

    public async Task<string> ApplyAsync(Guid id, bool featured, CancellationToken ct)
    {
        var work = db.Works.Where(g => g.Id == id);
        await work.ExecuteUpdateAsync(set => set.SetProperty(g => g.IsFeatured, featured), ct);
        var revision = Revision(id, await work.Select(g => EF.Property<uint>(g, "xmin")).SingleAsync(ct));
        return revision;
    }

    private IQueryable<SelectionCandidate> Project(IQueryable<WorkRecord> works) =>
        works.Select(g => new SelectionCandidate(
            new WorkSnapshot(g.Id, g.WorkspaceId, g.Audience, g.IsPublished,
                g.ActiveReleaseId != null && db.WorkReleases.Any(r =>
                    r.Id == g.ActiveReleaseId && r.WorkId == g.Id && r.IsValidated && r.ArtifactJson != null),
                g.HiddenAt != null, g.FirstPublishedAt != null),
            g.LiveTitle, g.LiveSuitability, g.IsFeatured, Revision(g.Id, EF.Property<uint>(g, "xmin")),
            db.WorkReleases.Where(r => r.WorkId == g.Id && r.Id == g.ActiveReleaseId && r.IsValidated &&
                r.ArtifactJson != null).Select(r => (Guid?)r.Id).SingleOrDefault()));

    // Bind the existing PostgreSQL concurrency token to this title. A feature/unfeature cycle invalidates old views.
    private static string Revision(Guid id, uint version) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{id:N}:{version}"))));
}

public sealed class AdministrationReceipts(AyrportDbContext db, TimeProvider clock) : IAdministrationReceipts
{
    public async Task<SelectionReceipt?> LockRequestAsync(Guid requestId, CancellationToken ct)
    {
        var key = $"ayrport:feature:{requestId:N}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        return await db.FeatureReceipts.AsNoTracking().Where(x => x.RequestId == requestId)
            .Select(x => new SelectionReceipt(x.Fingerprint, x.Revision)).SingleOrDefaultAsync(ct);
    }

    public void Record(Guid requestId, string fingerprint, string revision) =>
        db.FeatureReceipts.Add(new FeatureReceipt
        {
            RequestId = requestId, Fingerprint = fingerprint, Revision = revision, AppliedAt = clock.GetUtcNow()
        });
}
