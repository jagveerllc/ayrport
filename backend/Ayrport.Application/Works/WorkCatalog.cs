using System.Globalization;
using System.Text.Json.Serialization;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;

namespace Ayrport.Application.Works;

/// <summary>What a list shows of a published work.</summary>
/// <param name="Creators">The first <see cref="WorkView.MaxCreators"/> who made it.</param>
/// <param name="Color">What its page stands on, as its file says. Null for none.</param>
public sealed record WorkCard(Guid Id, string Slug, string Title, string Description, string? Action, IReadOnlyList<string> Categories,
    IReadOnlyList<string> Creators, ProfileSummary? Maker, [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string> Labels,
    ContentRating Content, string? CoverUrl, string? Alt, DateTimeOffset? PublishedAt, string? Color)
{
    /// <summary>The language of its texts. Null for a card that shows none of them yet.</summary>
    public string? Language { get; init; }

    /// <summary>What it costs and where to buy it, for a viewer who has to before they can open it.</summary>
    public PartForSale? Purchase { get; init; }
    public string? RemixCredit { get; init; }

    /// <summary>Its cover as small as there is, for where many show at once.</summary>
    [JsonIgnore]
    public string? ThumbUrl { get; init; }
}

/// <summary>
/// Where a list continues: a page of the catalog as it was at <see cref="At"/>. A hint only: every page checks
/// publication, access and quota again.
/// </summary>
public readonly record struct WorkCursor(int Page, DateTimeOffset At)
{
    public const int MaxPage = 100;

    /// <summary>The first page without a value; null for a cursor Ayrport didn't make.</summary>
    public static WorkCursor? Parse(string? value, DateTimeOffset now, string? category = null)
    {
        if (value is null) return new(0, now);
        var prefix = Prefix(category);
        if (!value.StartsWith(prefix, StringComparison.Ordinal) || value.Length > prefix.Length + 61 ||
            value[prefix.Length..].Split('.') is not [var number, var at] ||
            !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var page) || page > MaxPage ||
            !long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
            ticks < TimeSpan.TicksPerDay * 7 || ticks > now.UtcTicks) return null;
        return new(page, new DateTimeOffset(ticks, TimeSpan.Zero));
    }

    /// <summary>The page after this one, or null after the last one that a list reaches.</summary>
    public string? Next(string? category = null) =>
        Page < MaxPage ? $"{Prefix(category)}{Page + 1}.{At.UtcTicks}" : null;

    private static string Prefix(string? category) => category is null ? "v2." : $"v3.{category}.";
}

/// <param name="Labels">Only the works with these labels.</param>
/// <param name="Maker">Only the works of this profile.</param>
/// <param name="Team">What this Team shares with its members, instead of the public works.</param>
public sealed record WorkSearch(IReadOnlyList<string> Words, WorkCursor Cursor, IReadOnlyList<LabelFilter>? Labels = null, string? Maker = null,
    bool Touch = false, bool Controller = false, WorkspaceMembership? Team = null, string? Category = null);

/// <summary>A title that anyone with its link may open. <paramref name="Listed"/> says whether it is public too.</summary>
public sealed record OpenTitle(WorkCard Card, bool Listed);

/// <param name="Open">Every work that was looked at and can be shown.</param>
/// <param name="Cards">Of the chosen ones, without what they cost.</param>
public sealed record WorkLook(IReadOnlySet<Guid> Open, IReadOnlyDictionary<Guid, WorkCard> Cards);

/// <summary>
/// Works that <paramref name="viewer"/> may open now or could buy: the public ones, or a Team's own. A collection or a bookmark is an ordering of works,
/// never access to them, so both resolve their works here each time.
/// </summary>
public interface IWorkCatalog
{
    Task<ListPage<WorkCard>> PageAsync(WorkSearch search, string? viewer, CancellationToken ct = default);

    /// <summary>The given works that can be shown; none while discovery or delivery is switched off.</summary>
    Task<IReadOnlyDictionary<Guid, WorkCard>> ResolveAsync(IReadOnlyCollection<Guid> ids, string? viewer,
        CancellationToken ct = default);

    /// <summary>
    /// The given works for a list that only this person sees: what they can open with its link, so unlisted ones too, and
    /// each whatever its content rating.
    /// </summary>
    /// <param name="bought">
    /// They bought all of these. So no card says what one costs, and one stays while its workspace has no downloads left this month.
    /// </param>
    Task<IReadOnlyDictionary<Guid, WorkCard>> ResolveOwnAsync(IReadOnlyCollection<Guid> ids, string viewer, bool bought = false,
        CancellationToken ct = default);

    /// <summary>Those works that <see cref="ResolveAsync"/> would show, without their cards.</summary>
    Task<IReadOnlySet<Guid>> OpenAsync(IReadOnlyCollection<Guid> ids, string? viewer, CancellationToken ct = default);

    /// <summary>
    /// The works that can be shown, and the cards of those that <paramref name="choose"/> picks from them. What
    /// their publishers may do is asked once for both.
    /// </summary>
    Task<WorkLook> LookAsync(IReadOnlyCollection<Guid> ids, Func<IReadOnlySet<Guid>, IEnumerable<Guid>> choose,
        string? viewer, CancellationToken ct = default);

    /// <summary>
    /// A public or unlisted work as everyone sees it, or null. Also while its workspace has no traffic left this month: play pauses then,
    /// and the page stays.
    /// </summary>
    Task<OpenTitle?> FindOpenAsync(Guid id, CancellationToken ct = default);

    /// <summary>The pages of the works that everyone may open, the newest first.</summary>
    Task<IReadOnlyList<WorkPage>> ListPublicAsync(int most, CancellationToken ct = default);
}

/// <summary>
/// <c>GET /api/makers/{maker}/works</c>: one page of what somebody published. With <paramref name="Team"/>,
/// <c>GET /api/workspaces/{workspaceId}/team-works</c>: what that Team shares with its members, Viewers included. No
/// public list has those, so membership is checked for every page. Null for a Team that the viewer isn't in.
/// </summary>
public sealed record ListWorksQuery(string? Viewer, string? Query, string? Cursor,
    string? Maker = null, IReadOnlyList<string>? Labels = null,
    bool Touch = false, bool Controller = false, string? Team = null, string? Category = null) : IRequest<ListPage<WorkCard>?>;

public sealed class ListWorksQueryValidator : AbstractValidator<ListWorksQuery>
{
    public ListWorksQueryValidator(TimeProvider clock, CatalogOptions catalog)
    {
        RuleFor(x => x.Query).MaximumLength(CatalogSearch.MaxLength);
        RuleFor(x => x.Maker).MaximumLength(64);
        RuleFor(x => x.Labels).Custom((labels, context) =>
        {
            if (labels is not null && catalog.Labels.Unknown(labels) is { } problem)
                context.AddFailure(problem);
        });
        RuleFor(x => x.Category).Length(1, CatalogSearch.MaxLength);
        RuleFor(x => x.Cursor).Must((query, cursor) =>
            WorkCursor.Parse(cursor, clock.GetUtcNow(), query.Category) is not null)
            .WithMessage("This cursor is not one from an earlier page.");
    }
}

public sealed class ListWorksQueryHandler(IWorkCatalog works, IWorkspaceMemberships memberships, CatalogOptions catalog,
    TimeProvider clock) : IRequestHandler<ListWorksQuery, ListPage<WorkCard>?>
{
    public async Task<ListPage<WorkCard>?> Handle(ListWorksQuery request, CancellationToken cancellationToken)
    {
        WorkspaceMembership? team = null;
        if (request.Team is { } id)
        {
            team = request.Viewer is { Length: > 0 } viewer ? await memberships.GetAsync(id, viewer, cancellationToken) : null;
            if (team is null || team.WorkspaceId != id || team.Subject != request.Viewer) return null;
        }
        var search = new WorkSearch(CatalogSearch.WordsOf(request.Query),
            WorkCursor.Parse(request.Cursor, clock.GetUtcNow(), request.Category)!.Value,
            catalog.Labels.Filter(request.Labels ?? []),
            request.Maker, request.Touch, request.Controller, team, request.Category);
        return await works.PageAsync(search, request.Viewer, cancellationToken);
    }
}

/// <summary><c>POST /api/works/resolve</c>: the cards of the named works that can be shown, in the order asked.</summary>
public sealed record ResolveWorksQuery(string? Viewer, IReadOnlyList<Guid>? Ids) : IRequest<IReadOnlyList<WorkCard>>;

public sealed class ResolveWorksQueryValidator : AbstractValidator<ResolveWorksQuery>
{
    public const int MaxWorks = 100;

    public ResolveWorksQueryValidator() =>
        RuleFor(x => x.Ids).NotNull().Must(ids => ids is null || ids.Count <= MaxWorks)
            .WithMessage($"Name up to {MaxWorks} works.");
}

public sealed class ResolveWorksQueryHandler(IWorkCatalog works)
    : IRequestHandler<ResolveWorksQuery, IReadOnlyList<WorkCard>>
{
    public async Task<IReadOnlyList<WorkCard>> Handle(ResolveWorksQuery request, CancellationToken cancellationToken)
    {
        var ids = request.Ids!.Distinct().ToArray();
        var cards = await works.ResolveAsync(ids, request.Viewer, cancellationToken);
        return ids.Where(cards.ContainsKey).Select(id => cards[id]).ToArray();
    }
}
