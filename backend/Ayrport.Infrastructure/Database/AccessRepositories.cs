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
    public async Task<WorkDetails?> GetAsync(Guid workId, CancellationToken cancellationToken = default,
        bool current = false)
    {
        // A retired work (its publisher deleted their data) is gone for everyone, its editors included.
        var works = reader.Titles(db).AsNoTracking().Where(g => g.Id == workId && g.RetiredAt == null);
        var row = await (current ? ProjectCurrent(works) : Project(works)).SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : ToDetails(row);
    }

    public async Task<WorkReleaseNotes?> GetActiveReleaseNotesAsync(Guid workId,
        CancellationToken cancellationToken = default)
    {
        var release = await db.WorkReleases.AsNoTracking()
            .Where(r => r.WorkId == workId && r.IsValidated && r.ArtifactJson != null &&
                db.Works.Any(g => g.Id == workId && g.ActiveReleaseId == r.Id))
            .Select(r => new { r.Version, r.Notes })
            .SingleOrDefaultAsync(cancellationToken);
        return release is null || (release.Version is null && release.Notes is null)
            ? null
            : new WorkReleaseNotes(release.Version, release.Notes);
    }

    public async Task<IReadOnlyList<CatalogCandidate>> ListCatalogCandidatesAsync(string? viewer, CatalogOrder order,
        CatalogCursor? after, int take, CatalogSearch? search = null, CancellationToken cancellationToken = default)
    {
        // The filter is IX_Works_PublicCatalog's (a search filters the scanned rows further); each order's key is
        // computed per work, then the page continues after the cursor's key.
        var works = reader.Titles(db).AsNoTracking().PublishedArtifacts(db.WorkReleases)
            .Where(g => g.Audience == WorkAudience.Public);
        if (search?.Category is { } category)
        {
            // A containment lookup on the indexed JSONB document, before ranking and keyset pagination.
            // A hybrid matches at most once. Never match a historical or pending version of a title.
            var matches = db.WorkReleases.InCategory(category);
            works = works.Where(g => matches.Any(r => r.Id == g.ActiveReleaseId && r.WorkId == g.Id));
        }
        if (search?.IncludeMature != true)
            works = works.Where(g => g.LiveSuitability == ContentRating.General);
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
        if (search?.MobileFriendly == true)
            works = works.Where(g => g.LiveMobileFriendly);
        if (search?.Similar is { } similar)
            works = works.Where(g => g.Id != similar.WorkId).Labelled([similar.Label]);
        if (search?.Controller == true)
            works = works.Where(g => g.LiveInputDevices.Contains("gamepad"));
        if (search?.Words is { Count: > 0 } words)
            works = works.Named(words, search.Close, catalog.Labels,
                await people.SeenByAsync(viewer, cancellationToken), db.WorkReleases);
        var keyed = Keys(works, order, string.Join(' ', search?.Words ?? []));
        if (after is not null)
            keyed = keyed.Where(k => EF.Functions.LessThan(ValueTuple.Create(k.Score, k.At, k.Id),
                ValueTuple.Create(after.Score, after.At, after.Id)));
        var keys = await keyed.OrderByDescending(k => k.Score).ThenByDescending(k => k.At).ThenByDescending(k => k.Id)
            .Take(take).ToListAsync(cancellationToken);
        if (keys.Count == 0) return [];
        var ids = keys.Select(k => k.Id).ToArray();
        var rows = (await Project(works.Where(g => ids.Contains(g.Id)))
            .ToListAsync(cancellationToken)).ToDictionary(row => row.Id);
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
                    .Select(r => (DateTimeOffset?)(r.ValidatedAt ?? r.CreatedAt)).FirstOrDefault() ?? g.CreatedAt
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
                            : (long)(EF.Functions.TrigramsWordSimilarity(words, g.LiveTitle) * 20) * 1_000_000_000L) +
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

    /// <summary>
    /// The work as players see it, including validation of its active release.
    /// </summary>
    private IQueryable<WorkRow> Project(IQueryable<WorkRecord> works) => works.Select(g => new WorkRow(
        g.Id, g.WorkspaceId, g.Slug, g.LiveTitle, g.LiveDescription, g.LiveLabels, g.Audience, g.IsPublished,
        g.UpdatedAt, g.HiddenAt != null,
        g.ActiveReleaseId != null && db.WorkReleases.Any(r =>
            r.Id == g.ActiveReleaseId && r.WorkId == g.Id && r.IsValidated && r.ArtifactJson != null),
        g.LiveControls, g.LiveInputDevices, g.LiveMobileFriendly, g.DisplayMode,
        db.WorkReleases.Where(r => r.Id == g.ActiveReleaseId && r.WorkId == g.Id && r.IsValidated && r.ArtifactJson != null)
            .Select(r => (DateTimeOffset?)(r.ValidatedAt ?? r.CreatedAt)).FirstOrDefault(),
        g.LiveTags, g.FirstPublishedAt != null,
        new ContentRating(g.LiveSuitability, g.LiveContentNotes), g.LiveSupportUrl, g.LiveColor, g.ActiveReleaseId,
        g.CreatorProduct, g.CreatorSale, g.CreatorTips,
        db.RemixCopies.Where(c => c.WorkId == g.Id).Select(c => c.Credit).FirstOrDefault(),
        db.WorkReleases.Where(r => r.Id == g.ActiveReleaseId && r.WorkId == g.Id && r.IsValidated)
            .Select(r => r.ArtifactJson).FirstOrDefault()));

    /// <summary><see cref="Project"/> with the current details: what editors preview, also before a version is active.</summary>
    private IQueryable<WorkRow> ProjectCurrent(IQueryable<WorkRecord> works) => works.Select(g => new WorkRow(
        g.Id, g.WorkspaceId, g.Slug, g.Title, g.Description, g.Labels, g.Audience, g.IsPublished,
        g.UpdatedAt, g.HiddenAt != null,
        db.WorkReleases.Any(r => r.WorkId == g.Id && r.IsValidated && r.ArtifactJson != null),
        g.Controls, g.InputDevices, g.MobileFriendly, g.DisplayMode,
        db.WorkReleases.Where(r => r.Id == g.ActiveReleaseId && r.WorkId == g.Id && r.IsValidated && r.ArtifactJson != null)
            .Select(r => (DateTimeOffset?)(r.ValidatedAt ?? r.CreatedAt)).FirstOrDefault(),
        g.Tags, g.FirstPublishedAt != null,
        new ContentRating(g.Suitability, g.ContentNotes), g.SupportUrl, g.Color, g.ActiveReleaseId,
        g.CreatorProduct, g.CreatorSale, g.CreatorTips,
        db.RemixCopies.Where(c => c.WorkId == g.Id).Select(c => c.Credit).FirstOrDefault(),
        db.WorkReleases.Where(r => r.Id == g.ActiveReleaseId && r.WorkId == g.Id && r.IsValidated)
            .Select(r => r.ArtifactJson).FirstOrDefault()));

    private WorkDetails ToDetails(WorkRow row) => new(
        new WorkSnapshot(row.Id, row.WorkspaceId, row.Audience, row.IsPublished,
            row.HasValidatedRelease, row.IsHidden, row.WasPublic),
        row.Slug, row.Title, row.Description, catalog.Labels.Keep(row.Labels), row.Controls, row.InputDevices, row.MobileFriendly,
        row.DisplayMode, row.ReleasedAt, row.Tags, row.Rating,
        row.SupportUrl, Color: row.Color)
        {
            RemixCredit = row.RemixCredit,
            Artifact = ArtifactCard.From(row.ArtifactJson),
            Binding = row.Sale || row.Tips ? new(row.Id, row.Version, row.Product, row.Sale, row.Tips, WorkspaceId: row.WorkspaceId) : null
        };

    private sealed record WorkRow(Guid Id, string WorkspaceId, string Slug, string Title,
        string Description, string[] Labels, WorkAudience Audience, bool IsPublished, DateTimeOffset UpdatedAt,
        bool IsHidden,
        bool HasValidatedRelease, string Controls, string[] InputDevices,
        bool MobileFriendly, string DisplayMode, DateTimeOffset? ReleasedAt,
        string[] Tags, bool WasPublic, ContentRating Rating, string SupportUrl, string Color,
        Guid? Version, string? Product, bool Sale, bool Tips, string? RemixCredit, string? ArtifactJson);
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
