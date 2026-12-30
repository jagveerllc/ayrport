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

/// <summary>The mixed catalog: public works, or a Team's own, with a current release that their publisher may still serve.</summary>
public sealed class WorkCatalog(AyrportDbContext db, CatalogOptions catalog, StoryOptions stories,
    IWorkspaceEntitlements entitlements, ProfileDirectory people, IMakers makers, IWorkspaceDeliveryUsage usage, IGameMediaRepository media,
    TimeProvider clock, InstanceConfiguration instance, TitleReader reader, Purchases? purchases = null, FoundingCatalogOptions? founding = null,
    CreatorMarket? market = null, GameReadService? access = null) : IWorkCatalog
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
        var (kind, words, language, sort, cursor, labels, by, following, mobile, controller, team, category) = search;
        var me = await people.FindIdAsync(viewer, ct);
        var seen = people.VisibleTo(me);
        var titles = team is null ? Eligible()
            : Published().Where(g => g.Audience == GameAudience.Team && g.WorkspaceId == team.WorkspaceId);
        if (category is not null)
        {
            var matches = db.GameReleases.InCategory(category);
            titles = titles.Where(g => matches.Any(r => r.Id == g.ActiveReleaseId && r.GameId == g.Id));
        }
        if (mobile) titles = titles.Where(g => g.LiveMobileFriendly);
        if (controller) titles = titles.Where(g => g.LiveInputDevices.Contains("gamepad"));
        if (by is not null) titles = titles.Where(g => g.WorkspaceId == by);
        if (following)
            titles = titles.Where(g => db.Set<ProfileRelation>().Any(r =>
                r.SourceId == me && r.Kind == RelationKinds.Follow && r.TargetId == g.WorkspaceId));
        var (page, snapshot) = cursor;
        var lanes = new List<Queue<WorkCard>>();
        var endorsements = sort is WorkSorts.Undiscovered or WorkSorts.Popular
            ? await PublicSelectionsAsync(viewer, seen, snapshot, ct) : [];
        // Each medium gets one opportunity per round, regardless of the size of its catalog.
        foreach (var medium in catalog.EnabledKinds.Where(k => (kind == null || kind == k) && catalog.Discoverable(k, stories)))
        {
            var lane = new Queue<WorkCard>();
            var candidates = titles.Where(g => g.Kind == medium && (g.FirstPublishedAt ?? g.CreatedAt) <= snapshot)
                .Labelled(labels ?? []).Named(words, close, catalog.Labels, medium, seen, db.GameReleases);
            await foreach (var rows in BatchesAsync(candidates, sort, string.Join(' ', words), snapshot, endorsements, ct))
            {
                foreach (var card in await CardsAsync(rows, viewer, ct, team: team))
                {
                    if (language != null && !language.Equals(card.Language, StringComparison.OrdinalIgnoreCase)) continue;
                    lane.Enqueue(card);
                }
                if (lane.Count > (page + 1) * Size) break;
            }
            lanes.Add(lane);
        }
        var items = new List<WorkCard>();
        var passed = 0;
        while (lanes.Any(l => l.Count > 0) && items.Count <= Size)
            foreach (var lane in lanes)
                if (lane.TryDequeue(out var item) && passed++ >= page * Size) items.Add(item);
        return new(await PricedAsync(items.Take(Size).ToArray(), viewer, ct, maySell: team is null),
            sort != WorkSorts.Surprise && items.Count > Size ? cursor.Next(category, sort) : null);
    }

    // Private saves, unlisted collections and a curator's repeated selections never add votes.
    private async Task<Dictionary<Guid, int>> PublicSelectionsAsync(string? viewer, IQueryable<Profile> seen,
        DateTimeOffset snapshot, CancellationToken ct)
    {
        var selections = await CollectionStore.Visible(db, viewer, seen, byAddress: false, founding)
            .Where(c => c.Visibility == CollectionVisibility.Public && c.UpdatedAt <= snapshot && c.UpdatedAt >= snapshot.AddDays(-7))
            .OrderByDescending(c => c.UpdatedAt).ThenBy(c => c.Id).Take(100)
            .Select(c => new { c.Owner, c.ItemsJson }).ToArrayAsync(ct);
        return selections.SelectMany(c => CollectionStore.Entries(c.ItemsJson).Select(e => (c.Owner, e.Id)))
            .Distinct().GroupBy(v => v.Id).ToDictionary(g => g.Key, g => g.Count());
    }

    private async IAsyncEnumerable<Listing[]> BatchesAsync(IQueryable<GameRecord> candidates, string sort,
        string words, DateTimeOffset snapshot, Dictionary<Guid, int> endorsements, [EnumeratorCancellation] CancellationToken ct)
    {
        const int batch = 96;
        var newest = candidates.OrderByDescending(g => g.FirstPublishedAt ?? g.CreatedAt).ThenByDescending(g => g.Id);
        if (sort == WorkSorts.New)
        {
            for (var skip = 0; ; skip += batch)
            {
                var rows = await LoadAsync(newest.Skip(skip).Take(batch), ct);
                if (rows.Length > 0) yield return rows;
                if (rows.Length < batch) yield break;
            }
        }

        // Keep the ranking pass lightweight. Never fetch a whole catalog of editions or
        // bypass current access decisions. The cursor's snapshot fixes the rotation seed.
        const int window = 4096;
        var random = new Random(sort == WorkSorts.Surprise ? Random.Shared.Next() : (int)(snapshot.UtcTicks / TimeSpan.TicksPerHour));
        var since = snapshot.AddDays(-7);
        var day = CatalogOrder.For(CatalogSorts.Popular, snapshot).Since;
        for (var offset = 0; ; offset += window)
        {
            var keys = await newest.Skip(offset).Take(window).Select(g => new
            {
                g.Id, g.WorkspaceId, Likeness = words == "" ? 0d : EF.Functions.TrigramsWordSimilarity(words, g.LiveTitle),
                Engagement = sort == WorkSorts.Surprise ? 0L :
                    db.GameLikes.LongCount(l => l.GameId == g.Id && l.CreatedAt >= since && l.CreatedAt <= snapshot) +
                    db.GameDayPlayers.Where(p => p.GameId == g.Id && p.Day >= day)
                        .Select(p => p.SubjectHash).Distinct().LongCount() +
                    Math.Min(db.GamePlayDays.Where(d => d.GameId == g.Id && d.Day >= day)
                        .Sum(d => (long)(d.Plays - d.SignedInPlays)), (long)CatalogSorts.AnonymousPlaysCap)
            }).ToArrayAsync(ct);
            var ranked = keys.Select(k => new
            {
                k.Id, k.WorkspaceId, k.Likeness, Score = k.Engagement + endorsements.GetValueOrDefault(k.Id), Tie = random.Next()
            }).ToArray();
            // A search shows the titles most like its words first. Otherwise each publisher gets one turn before the list
            // returns to a prolific one.
            IEnumerable<Guid> order = sort == WorkSorts.Popular || words != ""
                ? ranked.OrderByDescending(k => k.Likeness).ThenByDescending(k => k.Score).Select(k => k.Id)
                : ranked.OrderBy(k => k.Score).ThenBy(k => k.Tie).GroupBy(k => k.WorkspaceId)
                    .SelectMany(group => group.Select((item, turn) => (item, turn)))
                    .OrderBy(x => x.turn).ThenBy(x => x.item.Score).ThenBy(x => x.item.Tie).Select(x => x.item.Id);
            foreach (var ids in order.Chunk(batch))
            {
                var live = (await LoadAsync(candidates.Where(g => ids.Contains(g.Id)), ct)).ToDictionary(x => x.Id);
                yield return ids.Where(live.ContainsKey).Select(id => live[id]).ToArray();
            }
            if (keys.Length < window) yield break;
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

    public async Task<IReadOnlyDictionary<Guid, string>> KindsAsync(IReadOnlyCollection<Guid> ids, string? viewer,
        CancellationToken ct = default) => (await AdmittedAsync(ids, viewer, ct)).Kinds;

    public async Task<WorkLook> LookAsync(IReadOnlyCollection<Guid> ids,
        Func<IReadOnlyDictionary<Guid, string>, IEnumerable<Guid>> choose, string? viewer, CancellationToken ct = default)
    {
        var (kinds, publishers) = await AdmittedAsync(ids, viewer, ct);
        var chosen = kinds.Count == 0 ? [] : choose(kinds).Distinct().ToArray();
        if (chosen.Length == 0) return new(kinds, new Dictionary<Guid, WorkCard>());
        var rows = await LoadAsync(Eligible().Where(g => chosen.Contains(g.Id)), ct);
        return new(kinds, (await CardsAsync(rows, viewer, ct, publishers: publishers)).ToDictionary(x => x.Id));
    }

    private async Task<(IReadOnlyDictionary<Guid, string> Kinds, Publishers Publishers)> AdmittedAsync(IReadOnlyCollection<Guid> ids,
        string? viewer, CancellationToken ct)
    {
        if (ids.Count == 0 || !On) return (new Dictionary<Guid, string>(), Publishers.None);
        var rows = await Eligible().Where(g => ids.Contains(g.Id))
            .Select(g => new
            {
                g.Id, g.Kind, g.WorkspaceId, g.LiveWork, g.LiveSuitability,
                HasEdition = db.GameReleases.Any(r => r.GameId == g.Id && r.Id == g.ActiveReleaseId && r.NativeJson != null)
            }).ToArrayAsync(ct);
        var publishers = await PublishersAsync(rows.Select(r => r.WorkspaceId), viewer, ct);
        return (rows.Where(r => (r.HasEdition || !PublicationKinds.IsNative(r.Kind)) && publishers.Seen.ContainsKey(r.WorkspaceId) &&
            Admits(r.Id, r.Kind, r.WorkspaceId, r.LiveWork, r.LiveSuitability, publishers.Grants.GetValueOrDefault(r.WorkspaceId),
                publishers.Used.GetValueOrDefault(r.WorkspaceId), viewer)).ToDictionary(r => r.Id, r => r.Kind), publishers);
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
            ? new(card, rows[0].Audience == GameAudience.Public) : null;
    }

    public async Task<IReadOnlyList<WorkPage>> ListPublicAsync(int most, CancellationToken ct = default)
    {
        if (!On) return [];
        var kinds = catalog.EnabledKinds.Where(k => catalog.Discoverable(k, stories)).ToArray();
        var rows = await Eligible().Where(g => kinds.Contains(g.Kind))
            .Select(g => new
            {
                g.Id, g.Kind, g.WorkspaceId, g.LiveWork, g.LiveSuitability,
                IsArtifact = db.GameReleases.Any(r => r.GameId == g.Id && r.Id == g.ActiveReleaseId && r.ArtifactJson != null),
                At = db.GameReleases.Where(r => r.GameId == g.Id && r.Id == g.ActiveReleaseId).Select(r => r.CreatedAt).First()
            }).OrderByDescending(g => g.At).Take(most).ToArrayAsync(ct);
        var workspaces = rows.Select(r => r.WorkspaceId).Distinct().ToArray();
        var grants = await entitlements.GetManyAsync(workspaces, ct);
        var seen = await makers.FindAsync(workspaces, viewer: null, ct);
        var pages = new List<WorkPage>(rows.Length);
        foreach (var row in rows)
            if (Suits(row.Kind, row.LiveWork, row.LiveSuitability) && seen.ContainsKey(row.WorkspaceId) &&
                IsServed(row.Id, row.WorkspaceId, grants.GetValueOrDefault(row.WorkspaceId), subject: null))
                pages.Add(new(row.Id, row.Kind, row.At, row.IsArtifact));
        return pages;
    }

    private bool On => instance.Enabled("discovery") && instance.Enabled("delivery");

    /// <summary>
    /// A public list shows titles for a general audience only; the page of another one asks first. A Team sees all of its
    /// own, and a person all that they saved or bought, each with its notice.
    /// </summary>
    private static bool Suits(string kind, WorkMetadata? work, string suitability, bool own = false) =>
        (own || suitability == ContentRating.General) && PublicationKinds.Valid(kind, work);

    /// <summary>Whether a list for this viewer, who sees its maker, has it now.</summary>
    private bool Admits(Guid id, string kind, string workspace, WorkMetadata? story, string suitability, PublishingEntitlement? grant,
        long used, string? subject, bool paused = false, WorkspaceMembership? team = null, bool own = false) =>
        catalog.Discoverable(kind, stories) && Suits(kind, story, suitability, own || team is not null) &&
        (paused || grant?.HasDeliveryLeft(used, team is null ? 1 : DownloadMeter.MemberFactor) == true) &&
        IsServed(id, workspace, grant, subject, team);

    /// <summary>Whether its publisher may serve it now, for a viewer who sees its maker.</summary>
    private bool IsServed(Guid id, string workspace, PublishingEntitlement? grant, string? subject,
        WorkspaceMembership? team = null) =>
        GameAccess.CanPlay(new GameSnapshot(id, workspace, team is null ? GameAudience.Public : GameAudience.Team, true, true, false), grant,
            new PlayerContext(subject, team, null, SeesMaker: true), clock.GetUtcNow()) == AccessDecision.Allowed;

    /// <summary>With the price of each work that the viewer would have to buy.</summary>
    private async Task<IReadOnlyList<WorkCard>> PricedAsync(IReadOnlyList<WorkCard> cards, string? viewer, CancellationToken ct, bool maySell = true)
    {
        var unbought = await purchases.UnboughtAsync(cards.Select(c => c.Id), viewer, ct, market, maySell, access);
        return unbought.Count == 0 ? cards : [.. cards.Select(c => c with { Purchase = unbought.GetValueOrDefault(c.Id) })];
    }

    private IQueryable<GameRecord> Eligible() => Published().Where(g => g.Audience == GameAudience.Public);

    private IQueryable<GameRecord> Open() => Published().Where(g => g.Audience == GameAudience.Public || g.Audience == GameAudience.Unlisted);

    private IQueryable<GameRecord> Published() => reader.Titles(db).AsNoTracking().Where(g =>
        g.IsPublished && g.HiddenAt == null && g.RetiredAt == null &&
        db.GameReleases.Any(r => r.GameId == g.Id && r.Id == g.ActiveReleaseId && r.IsValidated));

    private sealed record Listing(Guid Id, string Kind, string Workspace, string Title, string Description,
        string[] Labels, WorkMetadata? Work, DateTimeOffset? Published, Guid? ReleaseId, string? NativeJson,
        GameAudience Audience, ContentRating Rating, string Color, bool Paid, string? RemixCredit, string? ArtifactJson);

    private Task<Listing[]> LoadAsync(IQueryable<GameRecord> games, CancellationToken ct) =>
        games.Select(g => new Listing(g.Id, g.Kind, g.WorkspaceId, g.LiveTitle, g.LiveDescription, g.LiveLabels, g.LiveWork, g.FirstPublishedAt, g.ActiveReleaseId,
            db.GameReleases.Where(r => r.GameId == g.Id && r.Id == g.ActiveReleaseId).Select(r => r.NativeJson).FirstOrDefault(),
            g.Audience, new ContentRating(g.LiveSuitability, g.LiveContentNotes), g.LiveColor, g.CreatorSale,
            db.RemixCopies.Where(c => c.GameId == g.Id).Select(c => c.Credit).FirstOrDefault(),
            db.GameReleases.Where(r => r.GameId == g.Id && r.Id == g.ActiveReleaseId && r.IsValidated)
                .Select(r => r.ArtifactJson).FirstOrDefault())).ToArrayAsync(ct);

    /// <param name="paused">Also the works whose workspace has no downloads left this month.</param>
    /// <param name="team">The Team whose own works these are.</param>
    /// <param name="own">The list is only for the viewer.</param>
    /// <param name="publishers">What this request knows about their publishers already.</param>
    private async Task<List<WorkCard>> CardsAsync(Listing[] rows, string? subject, CancellationToken ct, bool paused = false,
        WorkspaceMembership? team = null, Publishers? publishers = null, bool own = false)
    {
        if (rows.Length == 0) return [];
        var (grants, seen, used) = publishers ?? await PublishersAsync(rows.Select(r => r.Workspace), subject, ct);
        var pictures = await media.ListLiveAsync(rows.Where(r => !PublicationKinds.IsNative(r.Kind)).Select(r => r.Id).ToArray(), ct);
        var result = new List<WorkCard>();
        foreach (var row in rows)
        {
            var grant = grants.GetValueOrDefault(row.Workspace);
            // A Team's members see its works also while its profile is hidden or it has none.
            if (!seen.TryGetValue(row.Workspace, out var maker) && team is null || !Admits(row.Id, row.Kind, row.Workspace, row.Work,
                    row.Rating.Suitability, grant, used.GetValueOrDefault(row.Workspace), subject, paused, team, own)) continue;
            var native = NativeEdition.Read(row.NativeJson);
            if (PublicationKinds.IsNative(row.Kind) && native == null) continue;
            // Paid editions contribute only public preview fields, even to unpriced
            // collection cards, link previews and structured metadata.
            var count = native?.Images.Length;
            if (row.Paid || purchases.Sells(row.Id))
            {
                if (row.RemixCredit is not null) continue;
                native = native?.Unbought(row.Paid);
            }
            var by = maker?.NextTo(row.Audience);
            if (row.Rating.IsMature)
            {
                result.Add(new(row.Id, row.Kind, row.Title, "", null, by, row.Work?.Language, [], row.Rating.Notes, null, null,
                    null, null, row.Published));
                continue;
            }
            string? url = null, thumb = null, alt = null;
            if (native?.Images.ElementAtOrDefault(native.CoverIndex) is { } cover)
            {
                string Address(string rendition) => $"/api/works/{row.Id}/images/{cover.Id}/{rendition}?releaseId={row.ReleaseId}";
                (url, thumb) = (Address("preview"), Address("thumb"));
                alt = cover.AltText;
            }
            else if (pictures.TryGetValue(row.Id, out var images) &&
                images.FirstOrDefault(i => i.Status == GameMediaStatus.Ready && i.Renditions.Count != 0) is { } image)
            {
                // Where a link is shown elsewhere, an SVG isn't: its smaller renditions are WebP.
                var renditions = image.SourceFormat.IsSvg() ? image.Renditions.Where(r => r.Name != "full") : image.Renditions;
                string Address(GameMediaRendition rendition) => GameMediaViews.PlayerUrl(row.Id, image.Id, rendition.Name, false);
                (url, thumb) = (Address(renditions.MinBy(r => Math.Abs(r.Width - 600))!), Address(renditions.MinBy(r => r.Width)!));
                alt = image.AltText;
            }
            result.Add(new(row.Id, row.Kind, row.Title, row.Description, row.Work?.Author,
                by, row.Work?.Language, catalog.Labels.Keep(row.Kind, row.Labels),
                row.Rating.Notes is { Length: > 0 } notes ? notes : null,
                url, alt, native?.Excerpt, native?.DurationSeconds, row.Published,
                row.Kind == PublicationKinds.Image ? count : null,
                row.Kind == PublicationKinds.Image && native?.Images.Any(i => i.Animated) == true, TitleColor.Shown(row.Color),
                ThumbUrl: thumb, RemixCredit: row.RemixCredit, Artifact: ArtifactCard.From(row.ArtifactJson)));
        }
        return result;
    }
}
