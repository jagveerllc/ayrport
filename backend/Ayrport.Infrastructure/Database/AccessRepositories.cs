using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Accounts;

namespace Ayrport.Infrastructure.Database;

public sealed class WorkRepository(AyrportDbContext db, ProfileDirectory people, CatalogOptions catalog, TitleReader reader) : IWorkRepository
{
    public async Task<WorkDetails?> GetAsync(Guid workId, CancellationToken cancellationToken = default) =>
        // A retired work (its publisher deleted it) is gone for everyone, its editors included.
        await Read(reader.Titles(db).AsNoTracking().Where(g => g.Id == workId && g.RetiredAt == null))
            .SingleOrDefaultAsync(cancellationToken) is { } row ? ToDetails(row) : null;

    public Task<Guid?> FindAsync(string workspaceId, string slug, CancellationToken cancellationToken = default) =>
        db.Works.Where(g => g.WorkspaceId == workspaceId && g.Slug == slug && g.RetiredAt == null)
            .Select(g => (Guid?)g.Id).SingleOrDefaultAsync(cancellationToken);

    public async Task<ActiveVersion?> GetActiveAsync(Guid workId, CancellationToken cancellationToken = default) =>
        await db.WorkReleases.AsNoTracking()
            .Where(r => r.WorkId == workId && r.IsValidated && db.Works.Any(g => g.Id == workId && g.ActiveReleaseId == r.Id))
            .SingleOrDefaultAsync(cancellationToken) is { Contents: { } contents } release
            ? new(release.Id, contents, release.Fingerprint, release.PackageBytes) : null;

    public async Task<IReadOnlyList<CatalogCandidate>> ListCatalogCandidatesAsync(string? viewer, CatalogOrder order,
        CatalogCursor? after, int take, CatalogSearch? search = null, CancellationToken cancellationToken = default)
    {
        // The filter is IX_Works_PublicCatalog's (a search filters the scanned rows further); each order's key is
        // computed per work, then the page continues after the cursor's key.
        var works = reader.Titles(db).AsNoTracking().Published(db.WorkReleases)
            .Where(g => g.Audience == WorkAudience.Public);
        if (search?.Category is { } category)
            works = works.Where(g => g.Categories.Contains(category));
        if (search?.IncludeMature != true)
            works = works.Where(g => g.ContentAudience != ContentRating.ForAdults);
        if (search?.Featured == true)
            works = works.Where(g => g.IsFeatured);
        if (search?.Following == true)
        {
            var me = await people.FindIdAsync(viewer, cancellationToken);
            works = works.Where(g => db.Set<ProfileRelation>().Any(r =>
                r.SourceId == me && r.Kind == RelationKinds.Follow && r.TargetId == g.WorkspaceId));
        }
        if (search?.Jam is { } jam)
            works = works.Where(g => db.JamEntries.Any(e => e.JamId == jam && e.WorkId == g.Id));
        works = works.Labelled(search?.Labels ?? []);
        if (search?.Touch == true)
            works = works.Where(g => g.Inputs.Contains("touch"));
        if (search?.Similar is { } similar)
            works = works.Where(g => g.Id != similar.WorkId).Labelled([similar.Label]);
        if (search?.Controller == true)
            works = works.Where(g => g.Inputs.Contains("gamepad"));
        if (search?.Words is { Count: > 0 } words)
            works = works.Named(words, search.Close, catalog.Labels,
                await people.SeenByAsync(viewer, cancellationToken));
        var keyed = Keys(works, order, string.Join(' ', search?.Words ?? []));
        if (after is not null)
            keyed = keyed.Where(k => EF.Functions.LessThan(ValueTuple.Create(k.Score, k.At, k.Id),
                ValueTuple.Create(after.Score, after.At, after.Id)));
        var keys = await keyed.OrderByDescending(k => k.Score).ThenByDescending(k => k.At).ThenByDescending(k => k.Id)
            .Take(take).ToListAsync(cancellationToken);
        if (keys.Count == 0) return [];
        var ids = keys.Select(k => k.Id).ToArray();
        var rows = (await Read(works.Where(g => ids.Contains(g.Id)))
            .ToListAsync(cancellationToken)).ToDictionary(row => row.Work.Id);
        // A work that changed between the two reads is skipped; the cursor still continues after its key.
        return keys.Where(k => rows.ContainsKey(k.Id))
            .Select(k => new CatalogCandidate(ToDetails(rows[k.Id]), new CatalogCursor(k.Score, k.At, k.Id)))
            .ToList();
    }

    /// <summary>
    /// Each work's key in <paramref name="order"/>: popular counts the week's distinct signed-in players (their hashed
    /// subjects) and its anonymous plays up to the cap; top counts likes. Ties go to the work published last, then to
    /// the larger id. Recently updated is by the active release's date. Popular works that a search finds come in the
    /// order of how like its words their titles are first.
    /// </summary>
    private IQueryable<CatalogKeyRow> Keys(IQueryable<WorkRecord> works, CatalogOrder order, string words)
    {
        var since = order.Since;
        return order.Sort switch
        {
            CatalogSorts.New => works.Select(g => new CatalogKeyRow
            {
                Id = g.Id, Score = 0L, At = g.FirstPublishedAt ?? g.CreatedAt
            }),
            CatalogSorts.Updated => works.Select(g => new CatalogKeyRow
            {
                Id = g.Id, Score = 0L,
                At = db.WorkReleases.Where(r => r.Id == g.ActiveReleaseId && r.WorkId == g.Id)
                    .Select(r => (DateTimeOffset?)r.CreatedAt).FirstOrDefault() ?? g.CreatedAt
            }),
            CatalogSorts.Top => works.Select(g => new CatalogKeyRow
            {
                Id = g.Id, Score = db.WorkLikes.LongCount(l => l.WorkId == g.Id),
                At = g.FirstPublishedAt ?? g.CreatedAt
            }),
            _ => works.Select(g => new CatalogKeyRow
            {
                Id = g.Id,
                Score = (words == "" ? 0L
                            : (long)(EF.Functions.TrigramsWordSimilarity(words, g.Title) * 20) * 1_000_000_000L) +
                        db.WorkDayPlayers.Where(p => p.WorkId == g.Id && p.Day >= since)
                            .Select(p => p.SubjectHash).Distinct().LongCount() +
                        Math.Min(db.WorkPlayDays.Where(d => d.WorkId == g.Id && d.Day >= since)
                            .Sum(d => (long)(d.Plays - d.SignedInPlays)), (long)CatalogSorts.AnonymousPlaysCap),
                At = g.FirstPublishedAt ?? g.CreatedAt
            })
        };
    }

    private sealed class CatalogKeyRow
    {
        public Guid Id { get; init; }
        public long Score { get; init; }
        public DateTimeOffset At { get; init; }
    }

    private IQueryable<Row> Read(IQueryable<WorkRecord> works) => works.Select(g => new Row
    {
        Work = g,
        ReleasedAt = db.WorkReleases.Where(r => r.Id == g.ActiveReleaseId && r.WorkId == g.Id && r.IsValidated)
            .Select(r => (DateTimeOffset?)r.CreatedAt).FirstOrDefault(),
        HasVersion = db.WorkReleases.Any(r => r.WorkId == g.Id && r.IsValidated),
        RemixCredit = db.RemixCopies.Where(c => c.WorkId == g.Id).Select(c => c.Credit).FirstOrDefault()
    });

    private WorkDetails ToDetails(Row row)
    {
        var work = row.Work;
        return new(new WorkSnapshot(work.Id, work.WorkspaceId, work.Audience, work.IsPublished, row.ReleasedAt is not null,
            work.IsHidden, work.FirstPublishedAt is not null, row.HasVersion), work.Slug, work.Title, work.Description, work.Content)
        {
            Labels = catalog.Labels.Keep(work.Labels),
            Tags = work.Tags,
            Language = work.Language,
            Creators = work.Creators,
            Action = work.Action,
            Categories = work.Categories,
            Layout = work.Layout,
            Inputs = work.Inputs,
            Color = work.Color,
            SupportUrl = work.SupportUrl,
            Download = work.Download,
            ReleasedAt = row.ReleasedAt,
            RemixCredit = row.RemixCredit,
            Binding = work.CreatorSale || work.CreatorTips ? new(work.Id, work.ActiveReleaseId, work.CreatorProduct,
                work.CreatorSale, work.CreatorTips, WorkspaceId: work.WorkspaceId) : null
        };
    }

    private sealed class Row
    {
        public required WorkRecord Work { get; init; }

        /// <summary>When its active version was taken in. Null without one.</summary>
        public DateTimeOffset? ReleasedAt { get; init; }
        public bool HasVersion { get; init; }
        public string? RemixCredit { get; init; }
    }
}

public sealed class PlayGrantRepository(AyrportDbContext db) : IPlayGrantRepository
{
    public async Task<PersonPlayGrant?> GetAsync(Guid workId, string subject, CancellationToken cancellationToken = default)
    {
        var row = await db.WorkPlayGrants.AsNoTracking()
            .SingleOrDefaultAsync(g => g.WorkId == workId && g.Subject == subject, cancellationToken);
        return row is null ? null : new PersonPlayGrant(row.WorkId, row.Subject, row.ExpiresAt);
    }
}
