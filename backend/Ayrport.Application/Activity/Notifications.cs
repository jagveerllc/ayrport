using System.Globalization;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Contracts.Notifications;
using Jagveer.Platform.Contracts;
using MediatR;
using EmailReader = Jagveer.Platform.Runtime.Email.NotificationReader;

namespace Ayrport.Application.Activity;

/// <summary>What a person hears about, as <c>?kind=</c> names it.</summary>
public static class NotificationKinds
{
    /// <summary>Somebody commented on a title of a workspace whose titles the person edits.</summary>
    public const string Comment = "comment";

    /// <summary>Somebody answered the person's own comment.</summary>
    public const string Reply = "reply";

    /// <summary>A build that the person uploaded was checked.</summary>
    public const string Upload = "upload";

    /// <summary>Somebody whose invitation expired asks for a new one, to a title that the person edits.</summary>
    public const string InvitationAsked = "invitation-asked";

    /// <summary>A moderator hid a title of a workspace whose titles the person edits.</summary>
    public const string TitleHidden = "title-hidden";

    /// <summary>A moderator hid the person's comment.</summary>
    public const string CommentHidden = "comment-hidden";

    /// <summary>A moderator hid the person's collection.</summary>
    public const string CollectionHidden = "collection-hidden";

    public static IReadOnlyList<string> All { get; } =
        [Comment, Reply, Upload, InvitationAsked, TitleHidden, CommentHidden, CollectionHidden];

    /// <summary>
    /// Worth an email to someone who hasn't seen them: what another person did. Accounts itself writes to people about what
    /// a moderator hid, and whoever uploads a build watches it or has a pipeline that does.
    /// </summary>
    public static IReadOnlyList<string> Emailed { get; } = [Comment, Reply, InvitationAsked];
}

/// <summary>An entry of the notifications page, with its kind for programs.</summary>
public sealed record NotificationView(Guid Id, string Text, DateTimeOffset CreatedAt, DateTimeOffset? ReadAt)
    : NotificationItem(Id, Text, CreatedAt, ReadAt)
{
    public required string Kind { get; init; }
}

/// <summary>Where a list continues: after this entry. The order is by time and then by id, both descending.</summary>
public sealed record NotificationCursor(DateTimeOffset At, Guid Id)
{
    public static NotificationCursor? Parse(string? value) =>
        value is { Length: <= 60 } && value.Split('.') is [var at, var id] &&
        long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) &&
        ticks <= DateTimeOffset.MaxValue.UtcTicks && Guid.TryParseExact(id, "N", out var entry)
            ? new(new DateTimeOffset(ticks, TimeSpan.Zero), entry) : null;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{At.UtcTicks}.{Id:N}");
}

/// <summary>One thing that happened.</summary>
public sealed record NotificationEvent
{
    public required string Kind { get; init; }

    /// <summary>The comment's, upload's, invitation's, title's or collection's own.</summary>
    public required Guid Id { get; init; }
    public required DateTimeOffset At { get; init; }
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>The name of the title, or of the collection. Empty for an upload that didn't become a title.</summary>
    public required string Title { get; init; }

    /// <summary>The title. Null for a collection, and for an upload that didn't become one.</summary>
    public Guid? WorkId { get; init; }
    public string? WorkspaceId { get; init; }

    /// <summary>The name of who wrote the comment, null when they show none, or the address of who asks.</summary>
    public string? By { get; init; }

    /// <summary>The comment. Null when it has spoilers.</summary>
    public string? Body { get; init; }

    /// <summary>Why an upload was refused. Null when it is ready.</summary>
    public string? ErrorCode { get; init; }
    public string? ErrorPlace { get; init; }
    public string? ErrorRule { get; init; }
}

/// <param name="Editing">The workspaces whose titles the person edits.</param>
public sealed record NotificationReader(string Subject, IReadOnlyList<string> Editing);

/// <summary>
/// Reads what happened from the comments, uploads and decisions themselves, so an entry goes when what it is about does.
/// Only what the person has seen and opened is stored for it.
/// </summary>
public interface INotificationStore
{
    /// <summary>The newest first, up to <paramref name="take"/>.</summary>
    Task<IReadOnlyList<NotificationEvent>> ListAsync(NotificationReader reader, IReadOnlyCollection<string> kinds,
        bool unread, NotificationCursor? after, int take, CancellationToken ct = default);

    /// <summary>What is unread and newer than the last <see cref="SeeAsync"/>, up to <paramref name="most"/>.</summary>
    Task<int> CountNewAsync(NotificationReader reader, int most, CancellationToken ct = default);

    Task SeeAsync(string subject, CancellationToken ct = default);

    /// <summary>Marks these read, or everything until now without <paramref name="ids"/>.</summary>
    Task ReadAsync(string subject, IReadOnlyList<Guid>? ids, CancellationToken ct = default);

    /// <summary>
    /// Who may have something unread of <see cref="NotificationKinds.Emailed"/> that came after <paramref name="after"/> and
    /// up to <paramref name="until"/>, by the workspaces they edited when <see cref="CountNewAsync"/> last ran for them.
    /// </summary>
    Task<IReadOnlyList<EmailReader>> ListUnseenAsync(DateTimeOffset after, DateTimeOffset until,
        CancellationToken ct = default);

    /// <summary>The emails to this person cover what came up to <paramref name="to"/>.</summary>
    Task SetMailedAsync(string subject, DateTimeOffset to, CancellationToken ct = default);
}

/// <summary><c>GET /api/notifications</c>: a page of what happened that is about the person.</summary>
public sealed record ListNotificationsQuery(string Subject, string? Cursor = null, bool Unread = false,
    IReadOnlyList<string>? Kinds = null, int Limit = ListNotificationsQuery.PageSize) : IRequest<ListPage<NotificationView>>
{
    public const int PageSize = 30;
}

public sealed class ListNotificationsQueryValidator : AbstractValidator<ListNotificationsQuery>
{
    public ListNotificationsQueryValidator()
    {
        RuleFor(x => x.Cursor).Must(cursor => NotificationCursor.Parse(cursor) is not null)
            .When(x => x.Cursor is not null).WithMessage("cursor isn't one that this list gave out.");
        RuleForEach(x => x.Kinds).Must(NotificationKinds.All.Contains)
            .WithMessage("'{PropertyValue}' isn't a kind of notification.");
    }
}

public sealed class ListNotificationsQueryHandler(IWorkspaceDirectory directory, INotificationStore store)
    : IRequestHandler<ListNotificationsQuery, ListPage<NotificationView>>
{
    public async Task<ListPage<NotificationView>> Handle(ListNotificationsQuery request,
        CancellationToken cancellationToken)
    {
        var workspaces = await NotificationReaders.EditedByAsync(directory, request.Subject, cancellationToken);
        var found = await store.ListAsync(new(request.Subject, [.. workspaces.Keys]),
            request.Kinds is { Count: > 0 } kinds ? kinds : NotificationKinds.All, request.Unread,
            NotificationCursor.Parse(request.Cursor), request.Limit + 1, cancellationToken);
        var page = found.Take(request.Limit).ToList();
        return new([.. page.Select(e => View(e, e.WorkspaceId is { } id ? workspaces.GetValueOrDefault(id) : null))],
            found.Count > request.Limit ? new NotificationCursor(page[^1].At, page[^1].Id).ToString() : null);
    }

    private static NotificationView View(NotificationEvent happened, WorkspaceView? workspace)
    {
        var (kind, title, by) = (happened.Kind, happened.Title, happened.By ?? "Someone");
        var page = $"/artifacts/{happened.WorkId}";
        var studio = $"/w/{workspace?.Slug}/works/{happened.WorkId}";
        var (text, url) = kind switch
        {
            NotificationKinds.Comment => ($"{by} commented on {title}", page + "#comments"),
            NotificationKinds.Reply => ($"{by} replied to your comment on {title}", page + "#comments"),
            NotificationKinds.Upload when happened.ErrorCode is null => ($"The new version of {title} is ready", studio),
            NotificationKinds.Upload when happened.WorkId is null =>
                ("The file that you uploaded can't be used", $"/w/{workspace?.Slug}"),
            NotificationKinds.Upload => ($"The new version of {title} can't be used", studio),
            NotificationKinds.InvitationAsked => ($"{by} asks for a new invitation to {title}", studio),
            NotificationKinds.TitleHidden => ($"A moderator hid {title}", studio),
            NotificationKinds.CommentHidden => ($"A moderator hid your comment on {title}", page + "#comments"),
            NotificationKinds.CollectionHidden => ($"A moderator hid your collection {title}", $"/collections/{happened.Id}"),
            _ => throw new ArgumentOutOfRangeException(nameof(happened), kind, null)
        };
        return new(happened.Id, text, happened.At, happened.ReadAt)
        {
            Kind = kind,
            By = happened.By,
            Quote = happened.ErrorCode is { } code ? PackageRejections.Explain(code, happened.ErrorPlace, happened.ErrorRule) : happened.Body,
            Place = workspace is { Kind: "Team" } ? workspace.Name : null,
            Url = url
        };
    }
}

/// <summary><c>GET /api/notifications/count</c>: the number beside the page's name in the bar.</summary>
public sealed record CountNewNotificationsQuery(string Subject) : IRequest<int>
{
    /// <summary>The bar shows 99+ above 99.</summary>
    public const int Most = 100;
}

public sealed class CountNewNotificationsQueryHandler(IWorkspaceDirectory directory, INotificationStore store)
    : IRequestHandler<CountNewNotificationsQuery, int>
{
    public async Task<int> Handle(CountNewNotificationsQuery request, CancellationToken cancellationToken)
    {
        var workspaces = await NotificationReaders.EditedByAsync(directory, request.Subject, cancellationToken);
        return await store.CountNewAsync(new(request.Subject, [.. workspaces.Keys]), CountNewNotificationsQuery.Most,
            cancellationToken);
    }
}

/// <summary><c>POST /api/notifications/seen</c>: the person has the page in front of them.</summary>
public sealed record SeeNotificationsCommand(string Subject) : IRequest;

public sealed class SeeNotificationsCommandHandler(INotificationStore store) : IRequestHandler<SeeNotificationsCommand>
{
    public Task Handle(SeeNotificationsCommand request, CancellationToken cancellationToken) =>
        store.SeeAsync(request.Subject, cancellationToken);
}

/// <summary><c>POST /api/notifications/read</c>: these are read, or all of them without <see cref="Ids"/>.</summary>
public sealed record ReadNotificationsCommand(string Subject, IReadOnlyList<Guid>? Ids) : IRequest;

public sealed class ReadNotificationsCommandValidator : AbstractValidator<ReadNotificationsCommand>
{
    public ReadNotificationsCommandValidator() =>
        RuleFor(x => x.Ids).Must(ids => ids is null or { Count: <= 100 }).WithMessage("ids takes up to 100 at once.");
}

public sealed class ReadNotificationsCommandHandler(INotificationStore store) : IRequestHandler<ReadNotificationsCommand>
{
    public Task Handle(ReadNotificationsCommand request, CancellationToken cancellationToken) =>
        store.ReadAsync(request.Subject, request.Ids, cancellationToken);
}

internal static class NotificationReaders
{
    /// <summary>The workspaces whose titles the person edits, by id.</summary>
    public static async Task<IReadOnlyDictionary<string, WorkspaceView>> EditedByAsync(IWorkspaceDirectory directory,
        string subject, CancellationToken ct) =>
        (await directory.ListAsync(subject, ct)).Where(w => w.Role != nameof(WorkspaceRole.Viewer))
            .ToDictionary(w => w.Id, StringComparer.Ordinal);
}
