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
/// A work for players, as they see it (its live details). <see cref="Media"/> holds ready images only; the
/// catalog's gallery is at most the cover, and only the work's page carries <see cref="Controls"/> and, for a signed-in
/// caller, <see cref="Liked"/>. <see cref="Maker"/> is who publishes it (null when the caller may not see them),
/// <see cref="ReleasedAt"/> when its active release was made, <see cref="DisplayMode"/> how the play page frames it,
/// <see cref="Plays"/> its plays of all time and <see cref="Likes"/> its signed-in players' likes. The page also has
/// <see cref="Release"/>, its active release's version label and notes (null when it has neither), and
/// <see cref="SupportUrl"/>, its publisher's page for tips or a shop (null for none). <see cref="Color"/> is what its page stands
/// on (<see cref="TitleColor"/>, null for none). <see cref="Featured"/> is for operators only: whether they chose it for the first page.
/// <see cref="Purchase"/> is what it costs and where to buy it, for a caller who has to before they can open it.
/// </summary>
public sealed record WorkView(Guid Id, string Slug, string Title, string Description, WorkMediaView Media,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string> Labels, IReadOnlyList<string> InputDevices,
    bool MobileFriendly, string DisplayMode, ProfileSummary? Maker, DateTimeOffset? ReleasedAt, long Plays, int Likes, string? Controls = null, bool? Liked = null,
    WorkReleaseNotes? Release = null,
    bool RequiresAcknowledgement = false, IReadOnlyList<string>? Tags = null,
    DateTimeOffset? PlayReturnsAt = null, string Suitability = ContentRating.General, string ContentNotes = "",
    string? SupportUrl = null, bool? Featured = null, string? Color = null, PartForSale? Purchase = null, PartForSale? Tip = null,
    string? RemixCredit = null, ArtifactCard? Artifact = null)
{
    /// <summary>What a title with mature themes shows until someone chooses to see it: its name and its notes.</summary>
    public static WorkView Notice(WorkDetails work) =>
        new(work.Access.Id, work.Slug, work.Title, "", WorkMediaView.Empty, [], [], false, work.DisplayMode, null,
            null, 0, 0, RequiresAcknowledgement: true, Suitability: work.Rating.Suitability,
            ContentNotes: work.Rating.Notes);

    /// <summary>
    /// The card of <paramref name="work"/>; with <paramref name="page"/>, everything its page shows (whether the
    /// caller likes it, when <paramref name="liked"/> is known, and its active <paramref name="release"/>'s notes).
    /// </summary>
    public static WorkView Of(WorkDetails work, WorkMediaView media, WorkCounts? counts = null,
        bool page = false, bool? liked = null, WorkReleaseNotes? release = null) =>
        new(work.Access.Id, work.Slug, work.Title, work.Description, media, work.Labels ?? [],
            work.InputDevices ?? [], work.MobileFriendly, work.DisplayMode,
            work.Maker, work.ReleasedAt,
            (counts ?? WorkCounts.None).Plays, (counts ?? WorkCounts.None).Likes,
            page ? work.Controls : null, page ? liked : null, page ? release : null,
            Tags: page ? work.Tags : null,
            Suitability: work.Rating.Suitability, ContentNotes: work.Rating.Notes,
            SupportUrl: page && work.SupportUrl is { Length: > 0 } support ? support : null,
            Color: TitleColor.Shown(work.Color), Purchase: work.Purchase, Tip: work.Tip, RemixCredit: work.RemixCredit,
            Artifact: work.Artifact);
}

/// <summary>The caller's view of one work: its card when they may play (or preview) it, otherwise why not.</summary>
public sealed record WorkDetailsResult(AccessDecision Decision, WorkView? Work = null);

/// <summary>
/// <c>GET /api/works/{workId}[?preview=true]</c>: the work's card for anyone who may play it now (anonymous callers
/// too) or once they have bought it, or its publisher's collaborators' private preview. Its image URLs carry the same preview flag, so the bytes
/// have exactly this read's access; they are public only when anonymous play is allowed.
/// </summary>
public sealed record GetWorkDetailsQuery(string? Subject, Guid WorkId, bool Preview)
    : IRequest<WorkDetailsResult>;

public sealed class GetWorkDetailsQueryHandler(WorkReadService access, IWorkMediaRepository media, IWorkLikes likes,
    IWorkRepository works, IFeaturedTitles featured, OperatorOptions operators, TimeProvider clock,
    AdministrationOptions administration)
    : IRequestHandler<GetWorkDetailsQuery, WorkDetailsResult>
{
    public async Task<WorkDetailsResult> Handle(GetWorkDetailsQuery request, CancellationToken cancellationToken)
    {
        var read = await access.ReadAsync(request.WorkId, request.Subject, preview: request.Preview,
            cancellationToken: cancellationToken, offer: OfferWanted.SaleOrTip);
        var title = read.Work ?? read.Unbought;
        if (!request.Preview && title is null &&
            (await access.ReadNoticeAsync(request.WorkId, request.Subject, cancellationToken)).Work is
                { Rating.IsMature: true } mature)
            return new(AccessDecision.Allowed, WorkView.Notice(mature));
        if (title is null)
            return new(read.Decision);
        var images = request.Preview
            ? await media.ListReadyAsync([request.WorkId], cancellationToken)
            : await media.ListLiveAsync([request.WorkId], cancellationToken);
        var isPublic = !request.Preview && !title.Rating.IsMature &&
            WorkMediaAccess.IsPublic(read, clock.GetUtcNow());
        var counts = await likes.CountAsync([request.WorkId], cancellationToken);
        bool? liked = request.Subject is null
            ? null
            : await likes.IsLikedAsync(request.WorkId, request.Subject, cancellationToken);
        var release = await works.GetActiveReleaseNotesAsync(request.WorkId, cancellationToken);
        return new(AccessDecision.Allowed, WorkView.Of(title, WorkMediaViews.Work(images[request.WorkId],
            (image, rendition) => WorkMediaViews.PlayerUrl(request.WorkId, image.Id, rendition, request.Preview),
            isPublic), counts.GetValueOrDefault(request.WorkId), page: true, liked: liked, release: release) with
        {
            PlayReturnsAt = await access.PlayReturnsAtAsync(read.Entitlement, request.Subject, cancellationToken),
            Featured = !administration.Enabled && !request.Preview && operators.IsOperator(request.Subject)
                ? await featured.HasAsync(request.WorkId, cancellationToken) : null
        });
    }
}

/// <summary>
/// One page of public artifacts, in one of the <see cref="CatalogSorts">orders</see>.
/// Null when checking the publishers takes longer than <see cref="Budget"/>. <see cref="Viewer"/> is null for a visitor.
/// </summary>
public sealed record ListCatalogQuery(string? Viewer, string? Cursor = null, string? Query = null, IReadOnlyList<string>? Labels = null, string? Sort = null,
    string? Mobile = null, string? Controller = null, bool IncludeMature = false, bool Featured = false, bool Following = false,
    string? Category = null)
    : IRequest<ListPage<WorkView>?>
{
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);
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
            if (labels is not null && catalog.Labels.Unknown(labels) is { } problem)
                context.AddFailure(problem);
        });
        RuleFor(x => x.Sort).Must(sort => sort is null || CatalogSorts.IsSort(sort))
            .WithMessage("Sort by popular, new, updated or top.");
        RuleFor(x => x.Mobile).Must(mobile => mobile is null or "true" or "false")
            .WithMessage("mobile must be true or false.");
        RuleFor(x => x.Controller).Must(controller => controller is null or "true" or "false")
            .WithMessage("controller must be true or false.");
    }
}

public sealed class ListCatalogQueryHandler(CatalogService catalog, IWorkMediaRepository media, IWorkLikes likes,
    TimeProvider clock, CatalogOptions options) : IRequestHandler<ListCatalogQuery, ListPage<WorkView>?>
{
    public async Task<ListPage<WorkView>?> Handle(ListCatalogQuery request,
        CancellationToken cancellationToken)
    {
        using var budget = new CancellationTokenSource(ListCatalogQuery.Budget, clock);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);
        try
        {
            var search = new CatalogSearch(CatalogSearch.WordsOf(request.Query),
                options.Labels.Filter(request.Labels ?? []), request.Mobile == "true",
                Controller: request.Controller == "true", IncludeMature: request.IncludeMature, Featured: request.Featured,
                Following: request.Following, Category: request.Category);
            var after = CatalogCursor.Parse(request.Cursor, request.Category, request.Sort);
            var page = await catalog.PageAsync(request.Viewer, after, search, request.Sort, timeout.Token);
            // Nothing has the words as they were typed: show the closest names, on one page.
            if (page.Items.Count == 0 && request.Cursor is null && search.Words.Count > 0)
                page = await catalog.PageAsync(request.Viewer, null, search with { Close = true }, null, timeout.Token)
                    with { NextCursor = null };
            return new(await WorkViews.CatalogAsync(page.Items, media, likes, timeout.Token), page.NextCursor);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}

/// <summary>
/// <c>GET /api/works/{workId}/similar</c>: "More like this" on a work's page, for anyone who may see that page (the
/// same access; 404 otherwise): up to <see cref="Count"/> other catalog works that share a label with it
/// (<see cref="CatalogLabels.Similar"/>), popular this week first. Empty for a work without labels; null when it took
/// longer than the catalog's budget.
/// </summary>
public sealed record ListSimilarWorksQuery(string? Subject, Guid WorkId) : IRequest<SimilarWorksResult>
{
    public const int Count = 6;
}

public sealed record SimilarWorksResult(AccessDecision Decision, IReadOnlyList<WorkView>? Works = null);

public sealed class ListSimilarWorksQueryHandler(WorkReadService access, CatalogService catalog,
    IWorkMediaRepository media, IWorkLikes likes, TimeProvider clock, CatalogOptions options)
    : IRequestHandler<ListSimilarWorksQuery, SimilarWorksResult>
{
    public async Task<SimilarWorksResult> Handle(ListSimilarWorksQuery request, CancellationToken cancellationToken)
    {
        var read = await access.ReadSampleAsync(request.WorkId, request.Subject, preview: false, toPlay: false, cancellationToken);
        // The page of a title that went offline suggests others too.
        if ((read.Work ?? read.Offline) is not { } work)
            return new(AccessDecision.NotFound);
        if (options.Labels.Similar(work.Labels ?? []) is not { } shared)
            return new(AccessDecision.Allowed, []);
        using var budget = new CancellationTokenSource(ListCatalogQuery.Budget, clock);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);
        try
        {
            var works = await catalog.ListAsync(request.Subject, ListSimilarWorksQuery.Count,
                search: new CatalogSearch([], Similar: new CatalogSimilar(request.WorkId, shared)), ct: timeout.Token);
            return new(AccessDecision.Allowed,
                await WorkViews.CatalogAsync(works.Select(c => c.Work).ToList(), media, likes, timeout.Token));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(AccessDecision.Allowed);
        }
    }
}

public static class WorkViews
{
    /// <summary>Catalog cards use live artwork.</summary>
    public static async Task<IReadOnlyList<WorkView>> CatalogAsync(IReadOnlyList<WorkDetails> works,
        IWorkMediaRepository media, IWorkLikes likes, CancellationToken ct)
    {
        if (works.Count == 0)
            return [];
        var ids = works.Select(work => work.Access.Id).ToList();
        var images = await media.ListLiveAsync(ids, ct);
        var counts = await likes.CountAsync(ids, ct);
        return works.Select(work => work.Rating.IsMature ? WorkView.Notice(work)
            : WorkView.Of(work, WorkMediaViews.Work(images[work.Access.Id],
                (image, rendition) => WorkMediaViews.PlayerUrl(work.Access.Id, image.Id, rendition, false),
                isPublic: work.Access.Audience == WorkAudience.Public, galleryLimit: 1), counts.GetValueOrDefault(work.Access.Id)))
            .ToList();
    }
}
