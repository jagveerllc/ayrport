using System.Runtime.CompilerServices;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Downloads;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Accounts;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Infrastructure.Works;

/// <summary>Public or Team titles with an active version that their publisher may still serve.</summary>
public sealed class WorkCatalog(AyrportDbContext db, CatalogOptions catalog,
    IWorkspaceEntitlements entitlements, ProfileDirectory people, IMakers makers, IWorkspaceDeliveryUsage usage, IWorkMediaRepository media,
    TimeProvider clock, InstanceConfiguration instance, TitleReader reader, Purchases? purchases = null, CreatorMarket? market = null,
    WorkReadService? access = null) : IWorkCatalog
{
    private const int Size = 24;

    public async Task<ListPage<WorkCard>> PageAsync(WorkSearch search, string? viewer, CancellationToken ct = default)
    {
        var found = await PageAsync(search, close: false, viewer, ct);
        // Nothing has the words as they were typed: show the closest names, on one page.
        return found.Items.Count == 0 && search.Cursor.Page == 0 && search.Words.Count > 0
            ? await PageAsync(search, close: true, viewer, ct) with { NextCursor = null }
            : found;
    }

    private async Task<ListPage<WorkCard>> PageAsync(WorkSearch search, bool close, string? viewer, CancellationToken ct)
    {
        var (words, cursor, labels, by, touch, controller, team, category) = search;
        var me = await people.FindIdAsync(viewer, ct);
        var seen = people.VisibleTo(me);
        var titles = team is null ? Eligible()
            : Published().Where(g => g.Audience == WorkAudience.Team && g.WorkspaceId == team.WorkspaceId);
        if (category is not null) titles = titles.Where(g => g.Categories.Contains(category));
        if (touch) titles = titles.Where(g => g.Inputs.Contains("touch"));
        if (controller) titles = titles.Where(g => g.Inputs.Contains("gamepad"));
        if (by is not null) titles = titles.Where(g => g.WorkspaceId == by);
        var (page, snapshot) = cursor;
        var candidates = titles.Where(g => (g.FirstPublishedAt ?? g.CreatedAt) <= snapshot)
            .Labelled(labels ?? []).Named(words, close, catalog.Labels, seen);
        // Skip only visible results, as grants and quotas can exclude titles in each batch.
        var skip = page * Size;
        var items = new List<WorkCard>(Size + 1);
        await foreach (var rows in BatchesAsync(candidates, ct))
        {
            foreach (var card in await CardsAsync(rows, viewer, ct, team: team))
            {
                if (skip > 0)
                {
                    skip--;
                    continue;
                }
                items.Add(card);
                if (items.Count > Size) break;
            }
            if (items.Count > Size) break;
        }
        return new(await PricedAsync(items.Take(Size).ToArray(), viewer, ct, maySell: team is null),
            items.Count > Size ? cursor.Next(category) : null);
    }

    private async IAsyncEnumerable<Listing[]> BatchesAsync(IQueryable<WorkRecord> candidates,
        [EnumeratorCancellation] CancellationToken ct)
    {
        const int batch = 96;
        var newest = candidates.OrderByDescending(g => g.FirstPublishedAt ?? g.CreatedAt).ThenByDescending(g => g.Id);
        for (var skip = 0; ; skip += batch)
        {
            var rows = await LoadAsync(newest.Skip(skip).Take(batch), ct);
            if (rows.Length > 0) yield return rows;
            if (rows.Length < batch) yield break;
        }
    }

    public async Task<IReadOnlyDictionary<Guid, WorkCard>> ResolveAsync(IReadOnlyCollection<Guid> ids, string? viewer,
        CancellationToken ct = default)
    {
        if (ids.Count == 0 || !On) return new Dictionary<Guid, WorkCard>();
        var rows = await LoadAsync(Eligible().Where(g => ids.Contains(g.Id)), ct);
        return (await PricedAsync(await CardsAsync(rows, viewer, ct), viewer, ct)).ToDictionary(x => x.Id);
    }

    public async Task<IReadOnlyDictionary<Guid, WorkCard>> ResolveOwnAsync(IReadOnlyCollection<Guid> ids, string viewer, bool bought = false,
        CancellationToken ct = default)
    {
        if (ids.Count == 0 || !On) return new Dictionary<Guid, WorkCard>();
        var rows = await LoadAsync(Open().Where(g => ids.Contains(g.Id)), ct);
        var cards = await CardsAsync(rows, viewer, ct, paused: bought, own: true);
        return (bought ? cards : await PricedAsync(cards, viewer, ct)).ToDictionary(x => x.Id);
    }

    public async Task<IReadOnlySet<Guid>> OpenAsync(IReadOnlyCollection<Guid> ids, string? viewer,
        CancellationToken ct = default) => (await AdmittedAsync(ids, viewer, ct)).Open;

    public async Task<WorkLook> LookAsync(IReadOnlyCollection<Guid> ids,
        Func<IReadOnlySet<Guid>, IEnumerable<Guid>> choose, string? viewer, CancellationToken ct = default)
    {
        var (open, publishers) = await AdmittedAsync(ids, viewer, ct);
        var chosen = open.Count == 0 ? [] : choose(open).Distinct().ToArray();
        if (chosen.Length == 0) return new(open, new Dictionary<Guid, WorkCard>());
        var rows = await LoadAsync(Eligible().Where(g => chosen.Contains(g.Id)), ct);
        return new(open, (await CardsAsync(rows, viewer, ct, publishers: publishers)).ToDictionary(x => x.Id));
    }

    private async Task<(IReadOnlySet<Guid> Open, Publishers Publishers)> AdmittedAsync(IReadOnlyCollection<Guid> ids,
        string? viewer, CancellationToken ct)
    {
        if (ids.Count == 0 || !On) return (new HashSet<Guid>(), Publishers.None);
        var rows = await Eligible().Where(g => ids.Contains(g.Id))
            .Select(g => new { g.Id, g.WorkspaceId, g.ContentAudience }).ToArrayAsync(ct);
        var publishers = await PublishersAsync(rows.Select(r => r.WorkspaceId), viewer, ct);
        return (rows.Where(r => publishers.Seen.ContainsKey(r.WorkspaceId) &&
            Admits(r.Id, r.WorkspaceId, r.ContentAudience, publishers.Grants.GetValueOrDefault(r.WorkspaceId),
                publishers.Used.GetValueOrDefault(r.WorkspaceId), viewer)).Select(r => r.Id).ToHashSet(), publishers);
    }

    /// <summary>What decides about the works of some workspaces, as it is now. Never kept for a later request.</summary>
    /// <param name="Seen">Those whose profile the viewer sees.</param>
    /// <param name="Used">What each delivered this month.</param>
    private sealed record Publishers(IReadOnlyDictionary<string, PublishingEntitlement?> Grants,
        IReadOnlyDictionary<string, Maker> Seen, IReadOnlyDictionary<string, long> Used)
    {
        public static readonly Publishers None = new(new Dictionary<string, PublishingEntitlement?>(),
            new Dictionary<string, Maker>(), new Dictionary<string, long>());
    }

    private async Task<Publishers> PublishersAsync(IEnumerable<string> workspaces, string? viewer, CancellationToken ct)
    {
        var ids = workspaces.Distinct().ToArray();
        return new(await entitlements.GetManyAsync(ids, ct), await makers.FindAsync(ids, viewer, ct), await usage.GetManyAsync(ids, ct));
    }

    public async Task<OpenTitle?> FindOpenAsync(Guid id, CancellationToken ct = default)
    {
        if (!On) return null;
        var rows = await LoadAsync(Open().Where(g => g.Id == id), ct);
        return (await PricedAsync(await CardsAsync(rows, subject: null, ct, paused: true), viewer: null, ct, maySell: false)).SingleOrDefault() is { } card
            ? new(card, rows[0].Work.Audience == WorkAudience.Public) : null;
    }

    public async Task<IReadOnlyList<WorkPage>> ListPublicAsync(int most, CancellationToken ct = default)
    {
        if (!On) return [];
        var rows = await Eligible()
            .Select(g => new
            {
                g.Id, g.WorkspaceId, g.Slug, g.ContentAudience,
                At = db.WorkReleases.Where(r => r.WorkId == g.Id && r.Id == g.ActiveReleaseId).Select(r => r.CreatedAt).First()
            }).OrderByDescending(g => g.At).Take(most).ToArrayAsync(ct);
        var workspaces = rows.Select(r => r.WorkspaceId).Distinct().ToArray();
        var grants = await entitlements.GetManyAsync(workspaces, ct);
        var seen = await makers.FindAsync(workspaces, viewer: null, ct);
        var pages = new List<WorkPage>(rows.Length);
        foreach (var row in rows)
            if (Suits(row.ContentAudience) && seen.GetValueOrDefault(row.WorkspaceId)?.Profile.Handle is { } handle &&
                IsServed(row.Id, row.WorkspaceId, grants.GetValueOrDefault(row.WorkspaceId), subject: null))
                pages.Add(new(handle, row.Slug, row.At));
        return pages;
    }

    private bool On => instance.Enabled("discovery") && instance.Enabled("delivery");

    /// <summary>
    /// A public list has no titles for adults; the page of one asks first. A Team sees all of its own, and a person all that they
    /// saved or bought, each with its notice.
    /// </summary>
    private static bool Suits(string audience, bool own = false) => own || audience != ContentRating.ForAdults;

    /// <summary>Whether a list for this viewer, who sees its maker, has it now.</summary>
    private bool Admits(Guid id, string workspace, string audience, PublishingEntitlement? grant,
        long used, string? subject, bool paused = false, WorkspaceMembership? team = null, bool own = false) =>
        Suits(audience, own || team is not null) &&
        (paused || grant?.HasDeliveryLeft(used, team is null ? 1 : DownloadMeter.MemberFactor) == true) &&
        IsServed(id, workspace, grant, subject, team);

    /// <summary>Whether its publisher may serve it now, for a viewer who sees its maker.</summary>
    private bool IsServed(Guid id, string workspace, PublishingEntitlement? grant, string? subject,
        WorkspaceMembership? team = null) =>
        WorkAccess.CanPlay(new WorkSnapshot(id, workspace, team is null ? WorkAudience.Public : WorkAudience.Team, true, true, false), grant,
            new PlayerContext(subject, team, null, SeesMaker: true), clock.GetUtcNow()) == AccessDecision.Allowed;

    /// <summary>With the price of each work that the viewer would have to buy.</summary>
    private async Task<IReadOnlyList<WorkCard>> PricedAsync(IReadOnlyList<WorkCard> cards, string? viewer, CancellationToken ct, bool maySell = true)
    {
        var unbought = await purchases.UnboughtAsync(cards.Select(c => c.Id), viewer, ct, market, maySell, access);
        return unbought.Count == 0 ? cards : [.. cards.Select(c => c with { Purchase = unbought.GetValueOrDefault(c.Id) })];
    }

    private IQueryable<WorkRecord> Eligible() => Published().Where(g => g.Audience == WorkAudience.Public);

    private IQueryable<WorkRecord> Open() => Published().Where(g => g.Audience == WorkAudience.Public || g.Audience == WorkAudience.Unlisted);

    private IQueryable<WorkRecord> Published() => reader.Titles(db).AsNoTracking().Published(db.WorkReleases);

    private sealed class Listing
    {
        public required WorkRecord Work { get; init; }
        public string? RemixCredit { get; init; }
    }

    private Task<Listing[]> LoadAsync(IQueryable<WorkRecord> works, CancellationToken ct) =>
        works.Select(g => new Listing
        {
            Work = g, RemixCredit = db.RemixCopies.Where(c => c.WorkId == g.Id).Select(c => c.Credit).FirstOrDefault()
        }).ToArrayAsync(ct);

    /// <param name="paused">Also the works whose workspace has no downloads left this month.</param>
    /// <param name="team">The Team whose own works these are.</param>
    /// <param name="own">The list is only for the viewer.</param>
    /// <param name="publishers">What this request knows about their publishers already.</param>
    private async Task<List<WorkCard>> CardsAsync(Listing[] rows, string? subject, CancellationToken ct, bool paused = false,
        WorkspaceMembership? team = null, Publishers? publishers = null, bool own = false)
    {
        if (rows.Length == 0) return [];
        var (grants, seen, used) = publishers ?? await PublishersAsync(rows.Select(r => r.Work.WorkspaceId), subject, ct);
        var pictures = await media.ListShownAsync(rows.Select(r => r.Work.Id).ToArray(), ct);
        var result = new List<WorkCard>();
        foreach (var row in rows)
        {
            var work = row.Work;
            var grant = grants.GetValueOrDefault(work.WorkspaceId);
            // A Team's members see its works also while its profile is hidden or it has none.
            if (!seen.TryGetValue(work.WorkspaceId, out var maker) && team is null || !Admits(work.Id, work.WorkspaceId,
                    work.ContentAudience, grant, used.GetValueOrDefault(work.WorkspaceId), subject, paused, team, own)) continue;
            // A community remix cannot become a paid listing.
            if (row.RemixCredit is not null && (work.CreatorSale || purchases.Sells(work.Id))) continue;
            var by = maker?.NextTo(work.Audience);
            if (work.Content.IsMature)
            {
                result.Add(new(work.Id, work.Slug, work.Title, "", null, [], [], by, [], work.Content, null, null,
                    work.FirstPublishedAt, null) { Language = work.Language });
                continue;
            }
            string? url = null, tile = null, alt = null;
            if (pictures.GetValueOrDefault(work.Id)?.FirstOrDefault(i =>
                    i.Renditions.Any(r => !i.SourceFormat.IsSvg() || r.Name != "full")) is { } image)
            {
                // Where a link is shown elsewhere, an SVG isn't: its smaller renditions are WebP.
                var renditions = image.SourceFormat.IsSvg() ? image.Renditions.Where(r => r.Name != "full") : image.Renditions;
                string Address(WorkMediaRendition rendition) => WorkMediaViews.PlayerUrl(work.Id, image.Id, rendition.Name, false);
                url = Address(renditions.Where(r => r.Name != MediaRenditions.Tile).MinBy(r => Math.Abs(r.Width - 600))!);
                tile = renditions.FirstOrDefault(r => r.Name == MediaRenditions.Tile) is { } square ? Address(square) : null;
                alt = image.AltText;
            }
            result.Add(new(work.Id, work.Slug, work.Title, work.Description, work.Action, work.Categories,
                [.. work.Creators.Take(WorkView.MaxCreators)], by, catalog.Labels.Keep(work.Labels), work.Content, url, alt,
                work.FirstPublishedAt, work.Color)
            {
                Language = work.Language, TileUrl = tile, RemixCredit = row.RemixCredit
            });
        }
        return result;
    }
}
