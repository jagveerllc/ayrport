using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Application.Common;
using Ayrport.Application.Media;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;

namespace Ayrport.Application.Access;

/// <summary>
/// A work for players. <see cref="Media"/> holds ready images only; a list's gallery is at most the cover, and only the work's page
/// says more of it. <see cref="Maker"/> is who publishes it (null when the caller may not see them), <see cref="ReleasedAt"/> when its
/// active release was made, <see cref="Creators"/> the first <see cref="MaxCreators"/> who made it, <see cref="Plays"/> its plays of all
/// time and <see cref="Likes"/> its signed-in players' likes. <see cref="Purchase"/> is what it costs and where to buy it, for a caller
/// who has to before they can open it.
/// </summary>
public sealed record WorkView(Guid Id, string Slug, string Title, string Description, WorkMediaView Media,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string> Labels, string? Action, IReadOnlyList<string> Categories,
    IReadOnlyList<string> Creators, ContentRating Content, string Layout, IReadOnlyList<string> Inputs, string? Color,
    ProfileSummary? Maker, DateTimeOffset? ReleasedAt, long Plays, int Likes)
{
    public const int MaxCreators = 3;

    public bool RequiresAcknowledgement { get; init; }
    public PartForSale? Purchase { get; init; }
    public PartForSale? Tip { get; init; }
    public string? RemixCredit { get; init; }

    // The rest is only on its page.
    public IReadOnlyList<string>? Tags { get; init; }

    /// <summary>For a signed-in caller.</summary>
    public bool? Liked { get; init; }

    /// <summary>Anybody can find and open it.</summary>
    public bool? Public { get; init; }

    /// <summary>The caller can keep its file now.</summary>
    public bool? Download { get; init; }

    /// <summary>
    /// Whether a signed-in caller agreed to give this work their name. Null when they weren't asked yet, or it has no use for one.
    /// </summary>
    public bool? ShowsName { get; init; }

    /// <summary>Its publisher's page for tips or a shop; null for none.</summary>
    public string? SupportUrl { get; init; }
    public DateTimeOffset? PlayReturnsAt { get; init; }

    /// <summary>For operators only: whether they chose it for the first page.</summary>
    public bool? Featured { get; init; }

    /// <summary>What the active version says about itself (<see cref="WorkFileView"/>).</summary>
    public JsonElement? File { get; init; }

    /// <summary>What a title with mature themes shows until someone chooses to see it: its name and its notes.</summary>
    public static WorkView Notice(WorkDetails work) => new(work.Access.Id, work.Slug, work.Title, "", WorkMediaView.Empty, [], work.Action,
        [], [], work.Content, work.Layout, [], null, work.Maker, null, 0, 0) { RequiresAcknowledgement = true };

    public static WorkView Card(WorkDetails work, WorkMediaView media, WorkCounts? counts = null) => new(work.Access.Id, work.Slug,
        work.Title, work.Description, media, work.Labels, work.Action, work.Categories, [.. work.Creators.Take(MaxCreators)], work.Content,
        work.Layout, work.Inputs, work.Color, work.Maker, work.ReleasedAt, (counts ?? WorkCounts.None).Plays, (counts ?? WorkCounts.None).Likes)
    {
        Purchase = work.Purchase, Tip = work.Tip, RemixCredit = work.RemixCredit
    };
}

/// <summary>
/// The statement of a version about itself, in the words of its file, which its maker wrote. It leaves out where its files are,
/// because a title for sale has the same page, and its boards and achievements, which have addresses of their own.
/// </summary>
/// <param name="Bytes">Of the file that people download.</param>
public sealed record WorkFileView(Guid Id, string Version, string Fingerprint, long Bytes, string Language,
    IReadOnlyDictionary<string, WorkTranslation>? Translations, IReadOnlyList<WorkCreator> Creators, string? Copyright,
    WorkFileView.LicenseView? License, WorkFileView.CoverView Cover, string? Date, string? Changes, string? Homepage,
    IReadOnlyList<WorkOrigin>? BasedOn, string? Action, IReadOnlyList<string>? Categories, ContentRating Content,
    WorkAccessibility? Accessibility, WorkDisplay? Display, IReadOnlyList<string>? Requires, IReadOnlyList<string>? Uses,
    IReadOnlyList<ChapterName>? Chapters)
{
    /// <param name="Text">The address of its text, when the file has it.</param>
    public sealed record LicenseView(string? Spdx, string? Name, string? Text);
    public sealed record CoverView(string Alt);

    /// <param name="notice">Somebody who hasn't agreed to see it yet, so no description in any language.</param>
    public static JsonElement Of(Guid workId, ActiveVersion active, bool notice)
    {
        var says = active.Contents;
        return WorkContents.Say(new WorkFileView(says.Id, says.Version, active.Fingerprint, active.Bytes, says.Language,
            notice ? null : says.Translations, says.Creators, says.Copyright,
            says.License is { } license
                ? new(license.Spdx, license.Name, license.File is null ? null : $"/api/works/{workId}/license") : null,
            new(says.Cover.Alt), says.Date, says.Changes, says.Homepage,
            says.BasedOn is { } sources ? [.. sources.Select(one => one with { License = one.License is { } of ? of with { File = null } : null })] : null,
            says.Action, says.Categories, says.Content, says.Accessibility, says.Display, says.Requires, says.Uses,
            says.Chapters.Count > 0 ? [.. says.Chapters.Select(ChapterName.Of)] : null));
    }
}

/// <summary>The caller's view of one work: its card when they may play (or preview) it, otherwise why not.</summary>
public sealed record WorkDetailsResult(AccessDecision Decision, WorkView? Work = null);

/// <summary>
/// <c>GET /api/works/{workId}[?preview=true]</c>: the work's page for anyone who may play it now (anonymous callers
/// too) or once they have bought it, or its publisher's collaborators' private preview. Its image URLs carry the same preview flag, so the bytes
/// have exactly this read's access; they are public only when anonymous play is allowed.
/// </summary>
public sealed record GetWorkDetailsQuery(string? Subject, Guid WorkId, bool Preview)
    : IRequest<WorkDetailsResult>;

/// <summary>
/// <c>GET /api/makers/{handle}/works/{slug}</c>: the same for the address of its page. A handle that its maker had before works too.
/// </summary>
public sealed record FindWorkDetailsQuery(string? Subject, string Handle, string Slug) : IRequest<WorkDetailsResult>;

public sealed class GetWorkDetailsQueryHandler(WorkReadService access, IWorkMediaRepository media, IWorkLikes likes,
    IWorkRepository works, IMakers makers, IWorkNameStore names, IFeaturedTitles featured, OperatorOptions operators, TimeProvider clock,
    AdministrationOptions administration)
    : IRequestHandler<GetWorkDetailsQuery, WorkDetailsResult>, IRequestHandler<FindWorkDetailsQuery, WorkDetailsResult>
{
    public async Task<WorkDetailsResult> Handle(FindWorkDetailsQuery request, CancellationToken cancellationToken) =>
        await makers.FindWorkspaceAsync(request.Handle, request.Subject, cancellationToken) is { } workspace &&
        await works.FindAsync(workspace, request.Slug, cancellationToken) is { } id
            ? await Handle(new GetWorkDetailsQuery(request.Subject, id, Preview: false), cancellationToken)
            : new(AccessDecision.NotFound);

    public async Task<WorkDetailsResult> Handle(GetWorkDetailsQuery request, CancellationToken cancellationToken)
    {
        var (subject, id) = (request.Subject, request.WorkId);
        var read = await access.ReadAsync(id, subject, preview: request.Preview,
            cancellationToken: cancellationToken, offer: OfferWanted.SaleOrTip);
        var title = read.Work ?? read.Unbought;
        if (!request.Preview && title is null &&
            (await access.ReadNoticeAsync(id, subject, cancellationToken)).Work is { Content.IsMature: true } mature)
            return new(AccessDecision.Allowed, WorkView.Notice(mature) with
            {
                Public = mature.Access.Audience == WorkAudience.Public,
                File = await works.GetActiveAsync(id, cancellationToken) is { } warned ? WorkFileView.Of(id, warned, notice: true) : null
            });
        if (title is null)
            return new(read.Decision);
        var images = await media.ListShownAsync([id], cancellationToken);
        var isPublic = !request.Preview && !title.Content.IsMature && WorkMediaAccess.IsPublic(read, clock.GetUtcNow());
        var counts = await likes.CountAsync([id], cancellationToken);
        var active = await works.GetActiveAsync(id, cancellationToken);
        return new(AccessDecision.Allowed, WorkView.Card(title, WorkMediaViews.Work(images[id],
            (image, rendition) => WorkMediaViews.PlayerUrl(id, image.Id, rendition, request.Preview), isPublic),
            counts.GetValueOrDefault(id)) with
        {
            Tags = title.Tags,
            Liked = subject is null ? null : await likes.IsLikedAsync(id, subject, cancellationToken),
            Public = title.Access.Audience == WorkAudience.Public,
            Download = !request.Preview && active is not null && access.MayDownload(read),
            ShowsName = subject is not null && active is { Contents: { } contents } && (contents.Asks("person") || contents.Boards.Count > 0)
                ? await names.FindChoiceAsync(id, subject, cancellationToken) : null,
            SupportUrl = title.SupportUrl is { Length: > 0 } support ? support : null,
            PlayReturnsAt = await access.PlayReturnsAtAsync(read.Entitlement, subject, cancellationToken),
            Featured = !administration.Enabled && !request.Preview && operators.IsOperator(subject)
                ? await featured.HasAsync(id, cancellationToken) : null,
            File = active is null ? null : WorkFileView.Of(id, active, notice: false)
        });
    }
}

/// <summary>
/// One page of public works, in one of the <see cref="CatalogSorts">orders</see>.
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
        RuleFor(x => x.Category).Length(1, CatalogSearch.MaxLength);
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
    /// <summary>What a list shows of each: its cover, and little of a title with mature themes.</summary>
    public static async Task<IReadOnlyList<WorkView>> CatalogAsync(IReadOnlyList<WorkDetails> works,
        IWorkMediaRepository media, IWorkLikes likes, CancellationToken ct)
    {
        if (works.Count == 0)
            return [];
        var ids = works.Select(work => work.Access.Id).ToList();
        var images = await media.ListShownAsync(ids, ct);
        var counts = await likes.CountAsync(ids, ct);
        return works.Select(work => work.Content.IsMature ? WorkView.Notice(work)
            : WorkView.Card(work, WorkMediaViews.Work(images[work.Access.Id],
                (image, rendition) => WorkMediaViews.PlayerUrl(work.Access.Id, image.Id, rendition, false),
                isPublic: work.Access.Audience == WorkAudience.Public, galleryLimit: 1), counts.GetValueOrDefault(work.Access.Id)))
            .ToList();
    }
}
