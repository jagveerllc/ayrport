using MediatR;

namespace Ayrport.Application.Access;

/// <summary>A game's plays of all time and its likes, as cards and its page show them.</summary>
public sealed record GameCounts(long Plays, int Likes)
{
    public static readonly GameCounts None = new(0, 0);
}

/// <summary>
/// Likes: one per signed-in player and game, which they add and take back. Erased with the player's data (their likes
/// go, and with them their part of every count).
/// </summary>
public interface IGameLikes
{
    /// <summary>Adds or removes the player's like (both idempotent) and answers the game's likes after it.</summary>
    Task<int> SetAsync(Guid gameId, string subject, bool liked, DateTimeOffset at, CancellationToken ct = default);

    Task<bool> IsLikedAsync(Guid gameId, string subject, CancellationToken ct = default);

    /// <summary>Each game's plays of all time and likes; a game with neither is <see cref="GameCounts.None"/>.</summary>
    Task<IReadOnlyDictionary<Guid, GameCounts>> CountAsync(IReadOnlyCollection<Guid> gameIds,
        CancellationToken ct = default);
}

public enum LikeDecision
{
    Done,
    SignInRequired,
    NotFound
}

/// <summary>The caller's like after the change, and the game's likes.</summary>
public sealed record GameLikeView(bool Liked, int Likes);

public sealed record LikeGameResult(LikeDecision Decision, GameLikeView? Like = null);

/// <summary>
/// <c>PUT</c> (like) or <c>DELETE</c> (take back) <c>/api/games/{gameId}/like</c>: for a signed-in player who may play
/// the game now, with the same access as its page; anyone else learns nothing about it (404).
/// </summary>
public sealed record LikeGameCommand(string? Subject, Guid GameId, bool Like) : IRequest<LikeGameResult>;

public sealed class LikeGameCommandHandler(GameReadService access, IGameLikes likes, TimeProvider clock)
    : IRequestHandler<LikeGameCommand, LikeGameResult>
{
    public async Task<LikeGameResult> Handle(LikeGameCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is null)
            return new(LikeDecision.SignInRequired);
        var read = await access.ReadAsync(request.GameId, request.Subject, preview: false, cancellationToken);
        if (read.Game is null)
            return new(LikeDecision.NotFound);
        var count = await likes.SetAsync(request.GameId, request.Subject, request.Like, clock.GetUtcNow(),
            cancellationToken);
        return new(LikeDecision.Done, new GameLikeView(request.Like, count));
    }
}
