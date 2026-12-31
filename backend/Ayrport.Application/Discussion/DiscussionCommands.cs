using Jagveer.Platform.Contracts.Formats;
using System.Text;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Discussion;

public enum DiscussionOutcome { Ok, Created, Unauthorized, Missing, Invalid, Disabled, Conflict, Throttled }

public sealed record DiscussionResult(DiscussionOutcome Outcome, object? Value = null)
{
    public static DiscussionResult Ok(object? value = null) => new(DiscussionOutcome.Ok, value);
    public static implicit operator DiscussionResult(DiscussionOutcome outcome) => new(outcome);
}

public abstract record CommentAction;
public sealed record PostComment(Guid? ClientRequestId, string? Text, Guid? ReplyToId, bool Spoiler = false) : CommentAction;
public sealed record LikeComment(Guid Id, bool Liked) : CommentAction;
public sealed record WithdrawComment(Guid Id) : CommentAction;
public sealed record HideComment(Guid Id, bool? Hidden) : CommentAction;
public sealed record EnableDiscussion(bool? Enabled) : CommentAction;

public sealed record ReadCommentsQuery(Guid WorkId, string? Subject, Guid? RootId, string? Cursor, int? Limit)
    : IRequest<DiscussionResult>;
public sealed record ChangeDiscussionCommand(Guid WorkId, string? Subject, CommentAction Action)
    : IRequest<DiscussionResult>;

public interface IDiscussionStore
{
    Task<DiscussionResult> ListAsync(ReadCommentsQuery query, bool canManage, CancellationToken ct);
    Task<DiscussionResult> WriteAsync(Guid workId, string subject, CommentAction action, CancellationToken ct);
}

/// <summary>Only the public publication participates. A preview, preview ID or launch cannot grant access.</summary>
public sealed class DiscussionHandlers(WorkReadService access, IWorkspaceMemberships memberships, IDiscussionStore store,
    IMakers people)
    : IRequestHandler<ReadCommentsQuery, DiscussionResult>, IRequestHandler<ChangeDiscussionCommand, DiscussionResult>
{
    private async Task<bool> CanManage(string workspace, string? subject, CancellationToken ct) =>
        subject != null && await memberships.GetAsync(workspace, subject, ct) is { Role: not WorkspaceRole.Viewer } m
        && m.Subject == subject && m.WorkspaceId == workspace;

    public async Task<DiscussionResult> Handle(ReadCommentsQuery request, CancellationToken ct)
    {
        var read = await access.ReadAsync(request.WorkId, request.Subject, preview: false, ct);
        if (read.Work?.Access.Audience.IsOpen() != true) return DiscussionOutcome.Missing;
        return NextTo(read.Work.Access.Audience,
            await store.ListAsync(request, await CanManage(read.Work.Access.WorkspaceId, request.Subject, ct), ct));
    }

    public async Task<DiscussionResult> Handle(ChangeDiscussionCommand request, CancellationToken ct)
    {
        if (request.Subject == null) return DiscussionOutcome.Unauthorized;
        var read = await access.ReadAsync(request.WorkId, request.Subject, preview: false, ct);
        if (read.Work?.Access.Audience.IsOpen() != true) return DiscussionOutcome.Missing;
        if (request.Action is HideComment or EnableDiscussion &&
            !await CanManage(read.Work.Access.WorkspaceId, request.Subject, ct)) return DiscussionOutcome.Missing;
        CommentAction? action = request.Action switch
        {
            PostComment post when post.ClientRequestId is { } key && key != Guid.Empty &&
                Cleaned(post.Text, 1000) is { } text => post with { Text = text },
            HideComment { Hidden: not null } or EnableDiscussion { Enabled: not null } or
                LikeComment or WithdrawComment => request.Action,
            _ => null
        };
        if (action == null) return DiscussionOutcome.Invalid;
        if (action is PostComment) await people.RequirePublicPersonAsync(request.Subject, ct);
        return NextTo(read.Work.Access.Audience, await store.WriteAsync(request.WorkId, request.Subject, action, ct));
    }

    private static DiscussionResult NextTo(WorkAudience audience, DiscussionResult result) => result with
    {
        Value = result.Value switch
        {
            CommentPage page => page with { Items = [.. page.Items.Select(c => c.NextTo(audience))] },
            CommentView comment => comment.NextTo(audience),
            var other => other
        }
    };

    private static string? Cleaned(string? raw, int limit)
    {
        if (raw == null || raw.Length > 4096 || raw.Contains('\0')) return null;
        var normalized = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var cleaned = ShownText.Clean(normalized, limit);
        return cleaned != null && cleaned.EnumerateRunes().Count() <= limit ? cleaned : null;
    }
}
