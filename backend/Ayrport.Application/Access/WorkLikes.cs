using MediatR;

namespace Ayrport.Application.Access;

/// <summary>A work's plays of all time and its likes, as cards and its page show them.</summary>
public sealed record WorkCounts(long Plays, int Likes)
{
    public static readonly WorkCounts None = new(0, 0);
}

/// <summary>
/// Likes: one per signed-in player and work, which they add and take back. Erased with the player's data (their likes
/// go, and with them their part of every count).
/// </summary>
public interface IWorkLikes
{
    /// <summary>Adds or removes the player's like (both idempotent) and answers the work's likes after it.</summary>
    Task<int> SetAsync(Guid workId, string subject, bool liked, DateTimeOffset at, CancellationToken ct = default);

    Task<bool> IsLikedAsync(Guid workId, string subject, CancellationToken ct = default);

    /// <summary>Each work's plays of all time and likes; a work with neither is <see cref="WorkCounts.None"/>.</summary>
    Task<IReadOnlyDictionary<Guid, WorkCounts>> CountAsync(IReadOnlyCollection<Guid> workIds,
        CancellationToken ct = default);
}

public enum LikeDecision
{
    Done,
    SignInRequired,
    NotFound
}

/// <summary>The caller's like after the change, and the work's likes.</summary>
public sealed record WorkLikeView(bool Liked, int Likes);

public sealed record LikeWorkResult(LikeDecision Decision, WorkLikeView? Like = null);

/// <summary>
/// <c>PUT</c> (like) or <c>DELETE</c> (take back) <c>/api/works/{workId}/like</c>: for a signed-in player who may play
/// the work now, with the same access as its page; anyone else learns nothing about it (404).
/// </summary>
public sealed record LikeWorkCommand(string? Subject, Guid WorkId, bool Like) : IRequest<LikeWorkResult>;

public sealed class LikeWorkCommandHandler(WorkReadService access, IWorkLikes likes, TimeProvider clock)
    : IRequestHandler<LikeWorkCommand, LikeWorkResult>
{
    public async Task<LikeWorkResult> Handle(LikeWorkCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is null)
            return new(LikeDecision.SignInRequired);
        var read = await access.ReadAsync(request.WorkId, request.Subject, preview: false, cancellationToken);
        if (read.Work is null)
            return new(LikeDecision.NotFound);
        var count = await likes.SetAsync(request.WorkId, request.Subject, request.Like, clock.GetUtcNow(),
            cancellationToken);
        return new(LikeDecision.Done, new WorkLikeView(request.Like, count));
    }
}
