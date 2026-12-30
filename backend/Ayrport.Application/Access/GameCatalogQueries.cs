using System.Text.Json.Serialization;
using Ayrport.Application.Common;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;

namespace Ayrport.Application.Access;

/// <summary>
/// A game for players, as they see it (its live details). <see cref="Media"/> holds ready images only; the
/// catalog's gallery is at most the cover, and only the game's page carries <see cref="Controls"/> and, for a signed-in
/// caller, <see cref="Liked"/>. <see cref="Maker"/> is who publishes it (null when the caller may not see them),
/// <see cref="ReleasedAt"/> when its active release was made, <see cref="DisplayMode"/> how the play page frames it,
/// <see cref="Plays"/> its plays of all time and <see cref="Likes"/> its signed-in players' likes. The page also has
/// <see cref="Release"/>, its active release's version label and notes (null when it has neither), and
/// <see cref="SupportUrl"/>, its publisher's page for tips or a shop (null for none). <see cref="Color"/> is what its page stands
/// on (<see cref="TitleColor"/>, null for none). <see cref="Featured"/> is for operators only: whether they chose it for the first page.
/// <see cref="Purchase"/> is what it costs and where to buy it, for a caller who has to before they can open it.
/// </summary>
public sealed record GameCardView(Guid Id, string Slug, string Title, string Description, GameMediaView Media,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string> Labels, IReadOnlyList<string> InputDevices,
    bool MobileFriendly, string DisplayMode, ProfileSummary? Maker, DateTimeOffset? ReleasedAt, long Plays, int Likes, string? Controls = null, bool? Liked = null,
    GameReleaseNotes? Release = null, string Kind = PublicationKinds.Game, WorkMetadata? Work = null,
    bool RequiresAcknowledgement = false, IReadOnlyList<string>? Tags = null,
    DateTimeOffset? PlayReturnsAt = null, string Suitability = ContentRating.General, string ContentNotes = "",
    string? SupportUrl = null, bool? Featured = null, string? Color = null, PartForSale? Purchase = null, PartForSale? Tip = null,
    string? RemixCredit = null, ArtifactCard? Artifact = null)
{
    /// <summary>What a title with mature themes shows until someone chooses to see it: its name and its notes.</summary>
    public static GameCardView Notice(GameDetails game) =>
        new(game.Access.Id, game.Slug, game.Title, "", GameMediaView.Empty, [], [], false, game.DisplayMode, null,
            null, 0, 0, Kind: game.Kind, RequiresAcknowledgement: true, Suitability: game.Rating.Suitability,
            ContentNotes: game.Rating.Notes, Work: game.Work is not { } work ? null : new WorkMetadata
            {
                Minutes = work.Minutes, Language = work.Language
            });

    /// <summary>
    /// The card of <paramref name="game"/>; with <paramref name="page"/>, everything its page shows (whether the
    /// caller likes it, when <paramref name="liked"/> is known, and its active <paramref name="release"/>'s notes).
    /// </summary>
    public static GameCardView Of(GameDetails game, GameMediaView media, GameCounts? counts = null,
        bool page = false, bool? liked = null, GameReleaseNotes? release = null) =>
        new(game.Access.Id, game.Slug, game.Title, game.Description, media, game.Labels ?? [],
            game.InputDevices ?? [], game.MobileFriendly, game.DisplayMode,
            game.Maker, game.ReleasedAt,
            (counts ?? GameCounts.None).Plays, (counts ?? GameCounts.None).Likes,
            page ? game.Controls : null, page ? liked : null, page ? release : null, game.Kind, game.Work,
            Tags: page ? game.Tags : null,
            Suitability: game.Rating.Suitability, ContentNotes: game.Rating.Notes,
            SupportUrl: page && game.SupportUrl is { Length: > 0 } support ? support : null,
            Color: TitleColor.Shown(game.Color), Purchase: game.Purchase, Tip: game.Tip, RemixCredit: game.RemixCredit,
            Artifact: game.Artifact);
}

/// <summary>The caller's view of one game: its card when they may play (or preview) it, otherwise why not.</summary>
public sealed record GameDetailsResult(AccessDecision Decision, GameCardView? Game = null);

/// <summary>
/// <c>GET /api/games/{gameId}[?preview=true]</c>: the game's card for anyone who may play it now (anonymous callers
/// too) or once they have bought it, or its publisher's collaborators' private preview. Its image URLs carry the same preview flag, so the bytes
/// have exactly this read's access; they are public only when anonymous play is allowed.
/// </summary>
public sealed record GetGameDetailsQuery(string? Subject, Guid GameId, bool Preview, string Kind = PublicationKinds.Game)
    : IRequest<GameDetailsResult>;

public sealed class GetGameDetailsQueryHandler(GameReadService access, IGameMediaRepository media, IGameLikes likes,
    IGameRepository games, IFeaturedTitles featured, OperatorOptions operators, TimeProvider clock,
    AdministrationOptions administration)
    : IRequestHandler<GetGameDetailsQuery, GameDetailsResult>
{
    public async Task<GameDetailsResult> Handle(GetGameDetailsQuery request, CancellationToken cancellationToken)
    {
        var read = await access.ReadAsync(request.GameId, request.Subject, preview: request.Preview,
            cancellationToken: cancellationToken, offer: OfferWanted.SaleOrTip);
        var title = read.Game ?? read.Unbought;
        if (!request.Preview && title is null &&
            (await access.ReadNoticeAsync(request.GameId, request.Subject, cancellationToken)).Game is
                { Rating.IsMature: true } mature && mature.Kind == request.Kind)
            return new(AccessDecision.Allowed, GameCardView.Notice(mature));
        if (title is null)
            return new(read.Decision);
        if (title.Kind != request.Kind) return new(AccessDecision.NotFound);
        var images = request.Preview
            ? await media.ListReadyAsync([request.GameId], cancellationToken)
            : await media.ListLiveAsync([request.GameId], cancellationToken);
        var isPublic = !request.Preview && !title.Rating.IsMature &&
            GameMediaAccess.IsPublic(read, clock.GetUtcNow());
        var counts = await likes.CountAsync([request.GameId], cancellationToken);
        bool? liked = request.Subject is null
            ? null
            : await likes.IsLikedAsync(request.GameId, request.Subject, cancellationToken);
        var release = await games.GetActiveReleaseNotesAsync(request.GameId, cancellationToken);
        return new(AccessDecision.Allowed, GameCardView.Of(title, GameMediaViews.Game(images[request.GameId],
            (image, rendition) => GameMediaViews.PlayerUrl(request.GameId, image.Id, rendition, request.Preview),
            isPublic), counts.GetValueOrDefault(request.GameId), page: true, liked: liked, release: release) with
        {
            PlayReturnsAt = await access.PlayReturnsAtAsync(read.Entitlement, request.Subject, cancellationToken),
            Featured = !administration.Enabled && !request.Preview && operators.IsOperator(request.Subject)
                ? await featured.HasAsync(request.GameId, cancellationToken) : null
        });
    }
}

/// <summary>
/// One page of the public games or stories, in one of the <see cref="CatalogSorts">orders</see>.
/// Null when checking the publishers takes longer than <see cref="Budget"/>. <see cref="Viewer"/> is null for a visitor.
/// </summary>
public sealed record ListCatalogQuery(string? Viewer, string? Cursor = null, string? Query = null, IReadOnlyList<string>? Labels = null, string? Sort = null,
    string? Mobile = null, StoryFilter? Story = null,
    string? Controller = null, bool IncludeMature = false, bool Featured = false, string? Category = null) : IRequest<ListPage<GameCardView>?>
{
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    public string Kind => Story is null ? PublicationKinds.Game : PublicationKinds.Story;
}

public sealed class ListCatalogQueryValidator : AbstractValidator<ListCatalogQuery>
{
    public ListCatalogQueryValidator(CatalogOptions catalog)
    {
        RuleFor(x => x.Category).Must(category => category is null || ArtifactProfile.IsSlug(category))
            .WithMessage("Choose one category using lowercase letters, digits and hyphens.");
        RuleFor(x => x.Cursor).Must((query, cursor) =>
            cursor is null || CatalogCursor.Parse(cursor, query.Category, query.Sort) is not null)
            .WithMessage("This cursor is not one from an earlier page.");
        RuleFor(x => x.Query).Must(query => query is null || query.Length <= CatalogSearch.MaxLength)
            .WithMessage("Search for at most 100 characters.");
        RuleFor(x => x.Labels).Custom((labels, context) =>
        {
            if (labels is not null && catalog.Labels.Unknown(context.InstanceToValidate.Kind, labels) is { } problem)
                context.AddFailure(problem);
        });
        RuleFor(x => x.Sort).Must(sort => sort is null || CatalogSorts.IsSort(sort))
            .WithMessage("Sort by popular, new, updated or top.");
        RuleFor(x => x.Story).Must(filter => filter is null || filter.IsValid())
            .WithMessage("Check the language and duration filters.");
        RuleFor(x => x.Mobile).Must(mobile => mobile is null or "true" or "false")
            .WithMessage("mobile must be true or false.");
        RuleFor(x => x.Controller).Must(controller => controller is null or "true" or "false")
            .WithMessage("controller must be true or false.");
    }
}

public sealed class ListCatalogQueryHandler(GameCatalogService catalog, IGameMediaRepository media, IGameLikes likes,
    TimeProvider clock, CatalogOptions options) : IRequestHandler<ListCatalogQuery, ListPage<GameCardView>?>
{
    public async Task<ListPage<GameCardView>?> Handle(ListCatalogQuery request,
        CancellationToken cancellationToken)
    {
        using var budget = new CancellationTokenSource(ListCatalogQuery.Budget, clock);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);
        try
        {
            var search = new CatalogSearch(CatalogSearch.WordsOf(request.Query),
                options.Labels.Filter(request.Kind, request.Labels ?? []), request.Mobile == "true", Story: request.Story,
                Controller: request.Controller == "true", IncludeMature: request.IncludeMature, Featured: request.Featured,
                Category: request.Category);
            var after = CatalogCursor.Parse(request.Cursor, request.Category, request.Sort);
            var page = await catalog.PageAsync(request.Viewer, after, search, request.Sort, timeout.Token);
            // Nothing has the words as they were typed: show the closest names, on one page.
            if (page.Items.Count == 0 && request.Cursor is null && search.Words.Count > 0)
                page = await catalog.PageAsync(request.Viewer, null, search with { Close = true }, null, timeout.Token)
                    with { NextCursor = null };
            return new(await GameCards.CatalogAsync(page.Items, media, likes, timeout.Token), page.NextCursor);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}

/// <summary>
/// <c>GET /api/games/{gameId}/similar</c>: "More like this" on a game's page, for anyone who may see that page (the
/// same access; 404 otherwise): up to <see cref="Count"/> other catalog games that share a label with it
/// (<see cref="CatalogLabels.Similar"/>), popular this week first. Empty for a game without labels; null when it took
/// longer than the catalog's budget.
/// </summary>
public sealed record ListSimilarGamesQuery(string? Subject, Guid GameId) : IRequest<SimilarGamesResult>
{
    public const int Count = 6;
}

public sealed record SimilarGamesResult(AccessDecision Decision, IReadOnlyList<GameCardView>? Games = null);

public sealed class ListSimilarGamesQueryHandler(GameReadService access, GameCatalogService catalog,
    IGameMediaRepository media, IGameLikes likes, TimeProvider clock, CatalogOptions options)
    : IRequestHandler<ListSimilarGamesQuery, SimilarGamesResult>
{
    public async Task<SimilarGamesResult> Handle(ListSimilarGamesQuery request, CancellationToken cancellationToken)
    {
        var read = await access.ReadSampleAsync(request.GameId, request.Subject, preview: false, toPlay: false, cancellationToken);
        // The page of a title that went offline suggests others too.
        if ((read.Game ?? read.Offline) is not { Kind: PublicationKinds.Game } game)
            return new(AccessDecision.NotFound);
        if (options.Labels.Similar(PublicationKinds.Game, game.Labels ?? []) is not { } shared)
            return new(AccessDecision.Allowed, []);
        using var budget = new CancellationTokenSource(ListCatalogQuery.Budget, clock);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);
        try
        {
            var games = await catalog.ListAsync(request.Subject, ListSimilarGamesQuery.Count,
                search: new CatalogSearch([], Similar: new CatalogSimilar(request.GameId, shared)), ct: timeout.Token);
            return new(AccessDecision.Allowed,
                await GameCards.CatalogAsync(games.Select(c => c.Game).ToList(), media, likes, timeout.Token));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(AccessDecision.Allowed);
        }
    }
}

public static class GameCards
{
    /// <summary>Catalog cards use live artwork.</summary>
    public static async Task<IReadOnlyList<GameCardView>> CatalogAsync(IReadOnlyList<GameDetails> games,
        IGameMediaRepository media, IGameLikes likes, CancellationToken ct)
    {
        if (games.Count == 0)
            return [];
        var ids = games.Select(game => game.Access.Id).ToList();
        var images = await media.ListLiveAsync(ids, ct);
        var counts = await likes.CountAsync(ids, ct);
        return games.Select(game => game.Rating.IsMature ? GameCardView.Notice(game)
            : GameCardView.Of(game, GameMediaViews.Game(images[game.Access.Id],
                (image, rendition) => GameMediaViews.PlayerUrl(game.Access.Id, image.Id, rendition, false),
                isPublic: game.Access.Audience == GameAudience.Public, galleryLimit: 1), counts.GetValueOrDefault(game.Access.Id)))
            .ToList();
    }
}
