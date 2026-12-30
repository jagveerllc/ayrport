using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Application.Works;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Publishing;

/// <summary>
/// A title as its workspace lists it. <paramref name="CanReturn"/>: it went offline when the workspace's right to publish
/// ended, and nothing but that right keeps it offline.
/// </summary>
public sealed record GameDraft(Guid Id, string WorkspaceId, string Slug, string Title, string Description,
    GameAudience Audience, DateTimeOffset CreatedAt, bool IsPublished = false,
    bool HasValidatedRelease = false, string Kind = PublicationKinds.Game, WorkMetadata? Work = null,
    bool IsHidden = false, bool CanReturn = false,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string>? Labels = null, bool Paid = false, long Price = 0,
    IReadOnlyList<string>? Tags = null, string ContentNotes = "");

/// <summary>
/// What the studio says a title is. <see cref="Offline"/>: it <see cref="GameDraft.CanReturn"/>. <see cref="Hidden"/>: a
/// moderator hid it, whatever else it is.
/// </summary>
public enum TitleState { Draft, Published, Offline, Hidden }

/// <summary>Which of its titles a workspace is looking for: those with every word in their title or slug.</summary>
public sealed record TitleFilter(IReadOnlyList<string> Words, string? Kind = null, TitleState? State = null,
    GameAudience? Audience = null);

/// <summary>
/// One page of a workspace's titles. <paramref name="Total"/> is how many the filter lets through on all pages.
/// </summary>
public sealed record TitlePage(IReadOnlyList<GameDraft> Items, string? NextCursor, int Total);

public enum DraftCreationDecision
{
    Created, SignInRequired, NotFound, Forbidden, PublisherOffline, QuotaExceeded, SlugConflict, CreateConflict, StorageFull
}

public sealed record DraftCreationResult(DraftCreationDecision Decision, GameDraft? Game = null);

/// <summary>Only the dedicated grant acceptance endpoint constructs a claim. No source bytes come from the recipient.</summary>
public sealed record RemixClaim(Guid GrantId, Guid RequestId, string Recipient, string TermsVersion, string Digest);

public sealed record CreationReceipt(string Key, string Request, string? Content, RemixClaim? Remix = null)
{
    public static CreationReceipt? For(CreateGameCommand request)
    {
        if (request.RequestId is not { } id) return null;
        static string Digest(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
        var scope = Digest(new { request.WorkspaceId, request.Subject, id });
        return new(scope, Digest(request), request.InitialDraft?.GetRawText(), request.Remix);
    }
}

public sealed record CreationAccess(DraftCreationDecision Decision, int? Titles = null, int? StorageMb = null);
public interface IGameDraftStore
{
    /// <summary>
    /// Adds the draft unless the workspace already has <paramref name="limit"/> games (null: no limit), deciding under
    /// the workspace's quota lock. A slug another game has is <see cref="DraftCreationDecision.SlugConflict"/>; a
    /// serialization failure (a concurrent creation) is <see cref="DraftCreationDecision.CreateConflict"/>.
    /// </summary>
    Task<DraftCreationResult> CreateWithinLimitAsync(GameDraft draft, int? limit, CreationReceipt? receipt,
        Func<Task<CreationAccess>> recheck,
        CancellationToken cancellationToken = default);

    /// <summary>The workspace's titles, most recently changed first.</summary>
    Task<IReadOnlyList<GameDraft>> ListAsync(string workspaceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of those that <paramref name="filter"/> lets through, in the same order: the one with this number,
    /// counted from 1, or the one after <paramref name="cursor"/>.
    /// </summary>
    Task<TitlePage> PageAsync(string workspaceId, TitleFilter filter, string? cursor, int? page, int? limit,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/games</c>: a private, unpublished draft, after current owning-workspace
/// checks (an editor of a workspace that may publish, within its <c>games</c> limit). Missing details are empty, and
/// a story, poem, graphic or track has the workspace's name as its byline.
/// </summary>
/// <param name="Slug">A name of its own for scripts to find it by. Without one it has a free one like its title.</param>
public sealed record CreateGameCommand(string? Subject, string WorkspaceId, string? Slug, string Title,
    string Description, string Kind = PublicationKinds.Game, WorkMetadata? Work = null,
    IReadOnlyList<string>? Labels = null, IReadOnlyList<string>? Tags = null, string? ContentNotes = null,
    Guid? RequestId = null, JsonElement? InitialDraft = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RemixClaim? Remix = null)
    : IRequest<DraftCreationResult>;

public sealed partial class CreateGameCommandValidator : AbstractValidator<CreateGameCommand>
{
    public CreateGameCommandValidator()
    {
        ClassLevelCascadeMode = CascadeMode.Stop;
        RuleFor(x => x).Must(x => PublicationKinds.IsKind(x.Kind) && (x.Work is null || PublicationKinds.Valid(x.Kind, x.Work)))
            .WithMessage("Choose what kind of title it is. " + WorkMetadata.Invalid);
        RuleFor(x => x).Must(x => x.InitialDraft is null ||
            x.RequestId is not null && x.InitialDraft is { ValueKind: JsonValueKind.Object } initial &&
            Encoding.UTF8.GetByteCount(initial.GetRawText()) <= WorkDrafts.MaxBytes &&
            StarterContent.Valid(x.Kind, initial))
            .WithMessage("Start with a buildable game project, a text-only story or a poem and a unique request ID.");
        RuleFor(x => x).Must(x => x.Remix is not { } remix ||
            x.InitialDraft is null && x.Subject == remix.Recipient && x.RequestId == remix.RequestId &&
            remix.RequestId != Guid.Empty && remix.GrantId != Guid.Empty)
            .WithMessage("Review this release and accept its terms before making a copy.");
        RuleFor(x => x.WorkspaceId).Must(id => !string.IsNullOrWhiteSpace(id) && id.Length <= 64)
            .WithMessage(Invalid);
        RuleFor(x => x.Slug).Must(slug => slug is null || slug.Length <= 120 && SlugPattern().IsMatch(slug))
            .WithMessage(Invalid);
        RuleFor(x => x.Title).Must(title => !string.IsNullOrWhiteSpace(title) && title.Trim().Length <= 200)
            .WithMessage(Invalid);
        RuleFor(x => x.Description).Must(description => description.Length <= 2000)
            .WithMessage(Invalid);
        RuleFor(x => x.Tags).Must(GameTags.IsValid).WithMessage(GameTags.Invalid);
        RuleFor(x => x.ContentNotes).Must(notes => notes is null || PlainText.Fits(notes, ContentRating.MaxNotes))
            .WithMessage($"Content notes have up to {ContentRating.MaxNotes} characters.");
    }

    private const string Invalid = "Check the title, slug and description.";

    [GeneratedRegex(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z")]
    private static partial Regex SlugPattern();
}

public sealed class CreateGameCommandHandler(
    IGameDraftStore drafts, IWorkspaceEntitlements entitlements, IWorkspaceMemberships memberships,
    IMakers makers, IWorkspaceDirectory directory, TimeProvider clock, CatalogOptions catalog, StoryOptions? stories = null,
    ProjectOptions? projects = null)
    : IRequestHandler<CreateGameCommand, DraftCreationResult>
{
    public async Task<DraftCreationResult> Handle(CreateGameCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is not { } subject)
            return new(DraftCreationDecision.SignInRequired);

        if (request.Kind == PublicationKinds.Story && stories?.Uploads != true)
            return new(DraftCreationDecision.NotFound);
        if (request.Kind == PublicationKinds.Game && request.InitialDraft is not null && projects?.Enabled != true)
            return new(DraftCreationDecision.NotFound);

        var membership = await memberships.GetAsync(request.WorkspaceId, subject, cancellationToken);
        var entitlement = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
        var access = GameAccess.CanPublish(request.WorkspaceId, subject, membership, entitlement, clock.GetUtcNow());
        if (access != AccessDecision.Allowed)
            return new(access switch
            {
                AccessDecision.NotFound => DraftCreationDecision.NotFound,
                AccessDecision.Forbidden => DraftCreationDecision.Forbidden,
                _ => DraftCreationDecision.PublisherOffline
            });

        var work = request.Work ?? (request.Kind == PublicationKinds.Game ? null : WorkMetadata.Of(request.Kind,
            await makers.BylineAsync(request.WorkspaceId, subject, cancellationToken) ??
            (await directory.FindAsync(subject, request.WorkspaceId, cancellationToken))?.Name ?? ""));
        var labels = catalog.Labels.Accept(request.Kind, request.Labels ?? []);
        async Task<CreationAccess> Recheck()
        {
            var member = await memberships.GetAsync(request.WorkspaceId, subject, cancellationToken);
            var current = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
            return GameAccess.CanPublish(request.WorkspaceId, subject, member, current, clock.GetUtcNow()) switch
            {
                AccessDecision.Allowed => new(DraftCreationDecision.Created, current?.Limit("games"),
                    current?.Limit("retained_bytes_mb")),
                AccessDecision.Forbidden => new(DraftCreationDecision.Forbidden),
                AccessDecision.NotFound => new(DraftCreationDecision.NotFound),
                _ => new(DraftCreationDecision.PublisherOffline)
            };
        }
        var receipt = CreationReceipt.For(request);
        foreach (var slug in request.Slug is { } given ? [given] : TitleSlug.Choices(request.Title, request.Kind))
        {
            var draft = new GameDraft(Guid.NewGuid(), request.WorkspaceId, slug, request.Title.Trim(),
                request.Description.Trim(), GameAudience.Private, clock.GetUtcNow(), Kind: request.Kind, Work: work,
                Labels: labels, Tags: GameTags.Normalize(request.Tags ?? []), ContentNotes: request.ContentNotes?.Trim() ?? "");
            var result = await drafts.CreateWithinLimitAsync(draft, entitlement?.Limit("games"), receipt, Recheck, cancellationToken);
            if (result.Decision != DraftCreationDecision.SlugConflict) return result;
        }
        return new(DraftCreationDecision.SlugConflict);
    }
}

/// <summary>The slug of a title that was made without one. All titles here share one set of slugs, so a common name may be taken.</summary>
public static class TitleSlug
{
    public static IReadOnlyList<string> Choices(string title, string kind)
    {
        var slug = Of(title, kind);
        return [slug, slug + "-2", slug + "-3", $"{slug}-{Guid.NewGuid().ToString("N")[..8]}"];
    }

    /// <summary>"Où est la mer ?" is ou-est-la-mer. A name without Latin letters or digits has the kind's.</summary>
    public static string Of(string title, string kind)
    {
        var slug = new StringBuilder();
        foreach (var c in title.Normalize(NormalizationForm.FormD).ToLowerInvariant())
            if (char.IsAsciiLetterOrDigit(c)) slug.Append(c);
            else if (c != '\'' && c != '’' && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark &&
                slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        var text = slug.ToString()[..Math.Min(slug.Length, 80)].Trim('-');
        return text.Length > 0 ? text : kind == PublicationKinds.Image ? "graphic" : kind;
    }
}

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/games</c>: a page of the workspace's titles, most recently changed first, for its
/// editors (not Viewers). Null for anyone else.
/// </summary>
public sealed record PageWorkspaceGamesQuery(string? Subject, string WorkspaceId, string? Query = null, string? Kind = null,
    string? State = null, string? Audience = null, string? Cursor = null, int? Page = null, int? Limit = null)
    : IRequest<TitlePage?>;

public sealed class PageWorkspaceGamesQueryValidator : AbstractValidator<PageWorkspaceGamesQuery>
{
    private const int MaxPage = 100_000;

    public PageWorkspaceGamesQueryValidator()
    {
        RuleFor(x => x.Query).MaximumLength(CatalogSearch.MaxLength)
            .WithMessage($"Search for at most {CatalogSearch.MaxLength} characters.");
        RuleFor(x => x.Kind).Must(kind => kind is null || CatalogOptions.Known(kind))
            .WithMessage("Use the kind game, story, poem, image or track.");
        RuleFor(x => x.State).IsEnumName(typeof(TitleState))
            .WithMessage($"Use the state {string.Join(", ", Enum.GetNames<TitleState>())}.");
        RuleFor(x => x.Audience).IsEnumName(typeof(GameAudience))
            .WithMessage($"Use the audience {string.Join(", ", Enum.GetNames<GameAudience>())}.");
        RuleFor(x => x.Page).InclusiveBetween(1, MaxPage).WithMessage($"Use a page from 1 to {MaxPage}.");
        RuleFor(x => x.Page).Null().When(x => x.Cursor is not null).WithMessage("Use a page or a cursor, not both.");
    }
}

public sealed class PageWorkspaceGamesQueryHandler(IGameDraftStore drafts, IWorkspaceMemberships memberships)
    : IRequestHandler<PageWorkspaceGamesQuery, TitlePage?>
{
    public async Task<TitlePage?> Handle(PageWorkspaceGamesQuery request, CancellationToken cancellationToken)
    {
        if (request.Subject is null || await memberships.GetAsync(request.WorkspaceId, request.Subject,
                cancellationToken) is not { Role: not WorkspaceRole.Viewer })
            return null;
        var filter = new TitleFilter(CatalogSearch.WordsOf(request.Query), request.Kind,
            request.State is { } state ? Enum.Parse<TitleState>(state) : null,
            request.Audience is { } audience ? Enum.Parse<GameAudience>(audience) : null);
        return await drafts.PageAsync(request.WorkspaceId, filter, request.Cursor, request.Page, request.Limit,
            cancellationToken);
    }
}

/// <summary>
/// All of the workspace's titles, for putting back what went offline. The same people as <see cref="PageWorkspaceGamesQuery"/>.
/// </summary>
public sealed record ListWorkspaceGamesQuery(string? Subject, string WorkspaceId) : IRequest<IReadOnlyList<GameDraft>?>;

public sealed class ListWorkspaceGamesQueryHandler(IGameDraftStore drafts, IWorkspaceMemberships memberships)
    : IRequestHandler<ListWorkspaceGamesQuery, IReadOnlyList<GameDraft>?>
{
    public async Task<IReadOnlyList<GameDraft>?> Handle(ListWorkspaceGamesQuery request,
        CancellationToken cancellationToken)
    {
        if (request.Subject is null)
            return null;
        var membership = await memberships.GetAsync(request.WorkspaceId, request.Subject, cancellationToken);
        return membership is { Role: not WorkspaceRole.Viewer }
            ? await drafts.ListAsync(request.WorkspaceId, cancellationToken)
            : null;
    }
}
