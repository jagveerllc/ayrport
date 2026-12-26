using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using Jagveer.Platform.Runtime.Profiles;

namespace Ayrport.Application.Discussion;

public sealed record DiscussionCount(int Comments, bool Enabled);

public interface IDiscussionStats
{
    Task<IReadOnlyDictionary<Guid, DiscussionCount>> GetAsync(IReadOnlyCollection<Guid> gameIds, string? viewer,
        CancellationToken ct);
}

/// <param name="ReplyTo">Who wrote the comment it answers.</param>
/// <param name="Author">Null when only its place in the thread is left.</param>
/// <param name="State"><c>visible</c>, <c>hidden</c> by the publisher, <c>withdrawn</c> or <c>removed</c>.</param>
/// <param name="Hidden">Only its author still sees it: a moderator hid it.</param>
public sealed record CommentView(Guid Id, Guid? RootId, Guid? ReplyToId, ProfileSummary? ReplyTo, ProfileSummary? Author,
    bool Mine, DateTimeOffset CreatedAt, string? Text, string State, int ReplyCount, int Likes, bool? Liked, bool Spoiler = false,
    bool CanDelete = false, bool Hidden = false)
{
    public CommentView NextTo(GameAudience audience) =>
        this with { Author = Author?.NextTo(audience), ReplyTo = ReplyTo?.NextTo(audience) };
}

public sealed record CommentPage(IReadOnlyList<CommentView> Items, string? NextCursor, int Comments, bool Enabled,
    bool CanManage);
