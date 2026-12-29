using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Publishing;

/// <summary>Takes a game down for good (Infrastructure's <c>GameRetirement</c>).</summary>
public interface IGameRetirement
{
    /// <summary>
    /// Retires the game in one transaction: offline and private, with what its publisher wrote, its releases, images
    /// and recordings, uploads in flight (<c>game-retired</c>), shares, invitations, launches and rooms gone. Players'
    /// saves, scores and preferences stay theirs, and its slug stays taken once it was published. False when it was
    /// already retired.
    /// </summary>
    Task<bool> RetireAsync(Guid gameId, DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>How a game deletion ended; the endpoint maps each to its problem.</summary>
public enum GameDeletionOutcome { Deleted, NotFound, RoleNotAllowed, Hidden, ConfirmationMismatch }

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/games/{gameId}/delete</c>: an Owner or Admin of the game's workspace deletes
/// it, confirming with its slug (<see cref="IGameRetirement"/>). It needs no publishing right, so a workspace whose
/// plan ended can still take its games down. A title that a moderator hid stays, for an appeal. A
/// retired game is not found, so it counts against no limit and lists nowhere.
/// </summary>
public sealed record DeleteGameCommand(string? Subject, string WorkspaceId, Guid GameId, string? Confirm)
    : IRequest<GameDeletionOutcome>;

public sealed class DeleteGameCommandHandler(
    IWorkspaceMemberships memberships, IStudioGameStore games, IGameRetirement retirement, TimeProvider clock,
    CreatorMarket? market = null)
    : IRequestHandler<DeleteGameCommand, GameDeletionOutcome>
{
    public async Task<GameDeletionOutcome> Handle(DeleteGameCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is not { } subject)
            return GameDeletionOutcome.NotFound;
        // A Viewer doesn't see the studio's games, so not this one either.
        var membership = await memberships.GetAsync(request.WorkspaceId, subject, cancellationToken);
        if (membership is null or { Role: WorkspaceRole.Viewer })
            return GameDeletionOutcome.NotFound;
        var game = await games.FindAsync(request.GameId, edit: false, cancellationToken);
        if (game is null || !string.Equals(game.WorkspaceId, request.WorkspaceId, StringComparison.Ordinal))
            return GameDeletionOutcome.NotFound;
        if (membership.Role is not (WorkspaceRole.Owner or WorkspaceRole.Admin))
            return GameDeletionOutcome.RoleNotAllowed;
        if (game.IsHidden)
            return GameDeletionOutcome.Hidden;
        if (!string.Equals(request.Confirm?.Trim(), game.Slug, StringComparison.Ordinal))
            return GameDeletionOutcome.ConfirmationMismatch;
        if (!await retirement.RetireAsync(game.Id, clock.GetUtcNow(), cancellationToken))
            return GameDeletionOutcome.NotFound;
        if (game.CreatorProduct is not null && market is not null) await market.FlushAsync(game.Id, cancellationToken);
        return GameDeletionOutcome.Deleted;
    }
}
