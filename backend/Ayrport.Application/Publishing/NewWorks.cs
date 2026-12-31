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
public sealed record NewWork(Guid Id, string WorkspaceId, string Slug, string Title, string Description,
    WorkAudience Audience, DateTimeOffset CreatedAt, bool IsPublished = false,
    bool HasValidatedRelease = false, bool IsHidden = false, bool CanReturn = false,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string>? Labels = null, bool Paid = false, long Price = 0,
    IReadOnlyList<string>? Tags = null, string ContentNotes = "");

/// <summary>
/// What the studio says a title is. <see cref="Offline"/>: it <see cref="NewWork.CanReturn"/>. <see cref="Hidden"/>: a
/// moderator hid it, whatever else it is.
/// </summary>
public enum TitleState { Draft, Published, Offline, Hidden }

/// <summary>Which of its titles a workspace is looking for: those with every word in their title or slug.</summary>
public sealed record TitleFilter(IReadOnlyList<string> Words, TitleState? State = null,
    WorkAudience? Audience = null);

/// <summary>
/// One page of a workspace's titles. <paramref name="Total"/> is how many the filter lets through on all pages.
/// </summary>
public sealed record TitlePage(IReadOnlyList<NewWork> Items, string? NextCursor, int Total);

public enum DraftCreationDecision
{
    Created, SignInRequired, NotFound, Forbidden, PublisherOffline, QuotaExceeded, SlugConflict, CreateConflict, StorageFull
}

public sealed record DraftCreationResult(DraftCreationDecision Decision, NewWork? Work = null);

/// <summary>Only the dedicated grant acceptance endpoint constructs a claim. No source bytes come from the recipient.</summary>
public sealed record RemixClaim(Guid GrantId, Guid RequestId, string Recipient, string TermsVersion, string Digest);

public sealed record CreationReceipt(string Key, string Request, string? Content, RemixClaim? Remix = null)
{
    public static CreationReceipt? For(CreateWorkCommand request)
    {
        if (request.RequestId is not { } id) return null;
        static string Digest(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
        var scope = Digest(new { request.WorkspaceId, request.Subject, id });
        return new(scope, Digest(request), request.InitialDraft?.GetRawText(), request.Remix);
    }
}

public sealed record CreationAccess(DraftCreationDecision Decision, int? Titles = null, int? StorageMb = null);
public interface INewWorkStore
{
    /// <summary>
    /// Adds the draft unless the workspace already has <paramref name="limit"/> works (null: no limit), deciding under
    /// the workspace's quota lock. A slug another work has is <see cref="DraftCreationDecision.SlugConflict"/>; a
    /// serialization failure (a concurrent creation) is <see cref="DraftCreationDecision.CreateConflict"/>.
    /// </summary>
    Task<DraftCreationResult> CreateWithinLimitAsync(NewWork draft, int? limit, CreationReceipt? receipt,
        Func<Task<CreationAccess>> recheck,
        CancellationToken cancellationToken = default);

    /// <summary>The workspace's titles, most recently changed first.</summary>
    Task<IReadOnlyList<NewWork>> ListAsync(string workspaceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of those that <paramref name="filter"/> lets through, in the same order: the one with this number,
    /// counted from 1, or the one after <paramref name="cursor"/>.
    /// </summary>
    Task<TitlePage> PageAsync(string workspaceId, TitleFilter filter, string? cursor, int? page, int? limit,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/works</c>: a private, unpublished draft, after current owning-workspace
/// checks (an editor of a workspace that may publish, within its <c>works</c> limit).
/// </summary>
/// <param name="Slug">A name of its own for scripts to find it by. Without one it has a free one like its title.</param>
public sealed record CreateWorkCommand(string? Subject, string WorkspaceId, string? Slug, string Title,
    string Description, IReadOnlyList<string>? Labels = null, IReadOnlyList<string>? Tags = null, string? ContentNotes = null,
    Guid? RequestId = null, JsonElement? InitialDraft = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RemixClaim? Remix = null)
    : IRequest<DraftCreationResult>;

public sealed partial class CreateWorkCommandValidator : AbstractValidator<CreateWorkCommand>
{
    public CreateWorkCommandValidator()
    {
        ClassLevelCascadeMode = CascadeMode.Stop;
        RuleFor(x => x).Must(x => x.InitialDraft is null ||
            x.RequestId is not null && x.InitialDraft is { ValueKind: JsonValueKind.Object } initial &&
            Encoding.UTF8.GetByteCount(initial.GetRawText()) <= WorkDrafts.MaxBytes &&
            StarterContent.Valid(initial))
            .WithMessage("Start with an artifact project and a unique request ID.");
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
        RuleFor(x => x.Tags).Must(WorkTags.IsValid).WithMessage(WorkTags.Invalid);
        RuleFor(x => x.ContentNotes).Must(notes => notes is null || PlainText.Fits(notes, ContentRating.MaxNotes))
            .WithMessage($"Content notes have up to {ContentRating.MaxNotes} characters.");
    }

    private const string Invalid = "Check the title, slug and description.";

    [GeneratedRegex(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z")]
    private static partial Regex SlugPattern();
}

public sealed class CreateWorkCommandHandler(
    INewWorkStore drafts, IWorkspaceEntitlements entitlements, IWorkspaceMemberships memberships,
    TimeProvider clock, CatalogOptions catalog,
    ProjectOptions? projects = null)
    : IRequestHandler<CreateWorkCommand, DraftCreationResult>
{
    public async Task<DraftCreationResult> Handle(CreateWorkCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is not { } subject)
            return new(DraftCreationDecision.SignInRequired);

        if ((request.InitialDraft is not null || request.Remix is not null) && projects?.Enabled != true)
            return new(DraftCreationDecision.NotFound);

        var membership = await memberships.GetAsync(request.WorkspaceId, subject, cancellationToken);
        var entitlement = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
        var access = WorkAccess.CanPublish(request.WorkspaceId, subject, membership, entitlement, clock.GetUtcNow());
        if (access != AccessDecision.Allowed)
            return new(access switch
            {
                AccessDecision.NotFound => DraftCreationDecision.NotFound,
                AccessDecision.Forbidden => DraftCreationDecision.Forbidden,
                _ => DraftCreationDecision.PublisherOffline
            });

        var labels = catalog.Labels.Accept(request.Labels ?? []);
        async Task<CreationAccess> Recheck()
        {
            var member = await memberships.GetAsync(request.WorkspaceId, subject, cancellationToken);
            var current = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
            return WorkAccess.CanPublish(request.WorkspaceId, subject, member, current, clock.GetUtcNow()) switch
            {
                AccessDecision.Allowed => new(DraftCreationDecision.Created, current?.Limit("games"),
                    current?.Limit("retained_bytes_mb")),
                AccessDecision.Forbidden => new(DraftCreationDecision.Forbidden),
                AccessDecision.NotFound => new(DraftCreationDecision.NotFound),
                _ => new(DraftCreationDecision.PublisherOffline)
            };
        }
        var receipt = CreationReceipt.For(request);
        foreach (var slug in request.Slug is { } given ? [given] : TitleSlug.Choices(request.Title))
        {
            var draft = new NewWork(Guid.NewGuid(), request.WorkspaceId, slug, request.Title.Trim(),
                request.Description.Trim(), WorkAudience.Private, clock.GetUtcNow(),
                Labels: labels, Tags: WorkTags.Normalize(request.Tags ?? []), ContentNotes: request.ContentNotes?.Trim() ?? "");
            var result = await drafts.CreateWithinLimitAsync(draft, entitlement?.Limit("games"), receipt, Recheck, cancellationToken);
            if (result.Decision != DraftCreationDecision.SlugConflict) return result;
        }
        return new(DraftCreationDecision.SlugConflict);
    }
}

/// <summary>The slug of a title that was made without one. All titles here share one set of slugs, so a common name may be taken.</summary>
public static class TitleSlug
{
    public static IReadOnlyList<string> Choices(string title)
    {
        var slug = Of(title);
        return [slug, slug + "-2", slug + "-3", $"{slug}-{Guid.NewGuid().ToString("N")[..8]}"];
    }

    /// <summary>"Où est la mer ?" is ou-est-la-mer. A name without Latin letters or digits has "title".</summary>
    public static string Of(string title)
    {
        var slug = new StringBuilder();
        foreach (var c in title.Normalize(NormalizationForm.FormD).ToLowerInvariant())
            if (char.IsAsciiLetterOrDigit(c)) slug.Append(c);
            else if (c != '\'' && c != '’' && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark &&
                slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        var text = slug.ToString()[..Math.Min(slug.Length, 80)].Trim('-');
        return text.Length > 0 ? text : "title";
    }
}

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/works</c>: a page of the workspace's titles, most recently changed first, for its
/// editors (not Viewers). Null for anyone else.
/// </summary>
public sealed record PageWorkspaceWorksQuery(string? Subject, string WorkspaceId, string? Query = null,
    string? State = null, string? Audience = null, string? Cursor = null, int? Page = null, int? Limit = null)
    : IRequest<TitlePage?>;

public sealed class PageWorkspaceWorksQueryValidator : AbstractValidator<PageWorkspaceWorksQuery>
{
    private const int MaxPage = 100_000;

    public PageWorkspaceWorksQueryValidator()
    {
        RuleFor(x => x.Query).MaximumLength(CatalogSearch.MaxLength)
            .WithMessage($"Search for at most {CatalogSearch.MaxLength} characters.");
        RuleFor(x => x.State).IsEnumName(typeof(TitleState))
            .WithMessage($"Use the state {string.Join(", ", Enum.GetNames<TitleState>())}.");
        RuleFor(x => x.Audience).IsEnumName(typeof(WorkAudience))
            .WithMessage($"Use the audience {string.Join(", ", Enum.GetNames<WorkAudience>())}.");
        RuleFor(x => x.Page).InclusiveBetween(1, MaxPage).WithMessage($"Use a page from 1 to {MaxPage}.");
        RuleFor(x => x.Page).Null().When(x => x.Cursor is not null).WithMessage("Use a page or a cursor, not both.");
    }
}

public sealed class PageWorkspaceWorksQueryHandler(INewWorkStore drafts, IWorkspaceMemberships memberships)
    : IRequestHandler<PageWorkspaceWorksQuery, TitlePage?>
{
    public async Task<TitlePage?> Handle(PageWorkspaceWorksQuery request, CancellationToken cancellationToken)
    {
        if (request.Subject is null || await memberships.GetAsync(request.WorkspaceId, request.Subject,
                cancellationToken) is not { Role: not WorkspaceRole.Viewer })
            return null;
        var filter = new TitleFilter(CatalogSearch.WordsOf(request.Query),
            request.State is { } state ? Enum.Parse<TitleState>(state) : null,
            request.Audience is { } audience ? Enum.Parse<WorkAudience>(audience) : null);
        return await drafts.PageAsync(request.WorkspaceId, filter, request.Cursor, request.Page, request.Limit,
            cancellationToken);
    }
}

/// <summary>
/// All of the workspace's titles, for putting back what went offline. The same people as <see cref="PageWorkspaceWorksQuery"/>.
/// </summary>
public sealed record ListWorkspaceWorksQuery(string? Subject, string WorkspaceId) : IRequest<IReadOnlyList<NewWork>?>;

public sealed class ListWorkspaceWorksQueryHandler(INewWorkStore drafts, IWorkspaceMemberships memberships)
    : IRequestHandler<ListWorkspaceWorksQuery, IReadOnlyList<NewWork>?>
{
    public async Task<IReadOnlyList<NewWork>?> Handle(ListWorkspaceWorksQuery request,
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
