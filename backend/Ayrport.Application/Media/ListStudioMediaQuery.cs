using Ayrport.Application.Access;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/games/{gameId}/media</c>: every image that isn't deleted, with its
/// processing status, for a non-Viewer member of the owning workspace. No publishing plan is needed.
/// </summary>
public sealed record ListStudioMediaQuery(string? Subject, string WorkspaceId, Guid GameId)
    : IRequest<MediaResult<StudioMediaListView>>;

public sealed class ListStudioMediaQueryHandler(
    IGameRepository games, IWorkspaceMemberships memberships, IGameMediaRepository media)
    : IRequestHandler<ListStudioMediaQuery, MediaResult<StudioMediaListView>>
{
    public async Task<MediaResult<StudioMediaListView>> Handle(ListStudioMediaQuery request,
        CancellationToken cancellationToken)
    {
        var game = await StudioMediaAccess.ReadableAsync(games, memberships, request.Subject, request.WorkspaceId,
            request.GameId, cancellationToken);
        if (game is null)
            return MediaOutcome.NotFound;
        var items = await media.ListAsync(request.GameId, cancellationToken);
        return MediaResult<StudioMediaListView>.Ok(new(
            items.Select(item => GameMediaViews.Studio(item, request.WorkspaceId, game.Access.IsHidden))
                .ToList(),
            MediaLimitsView.Current));
    }
}
