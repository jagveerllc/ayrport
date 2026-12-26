using Ayrport.Application.Access;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary><c>GET …/media/{mediaId}</c>: one image, which the studio polls until it is ready or failed.</summary>
public sealed record GetStudioMediaQuery(string? Subject, string WorkspaceId, Guid GameId, Guid MediaId)
    : IRequest<MediaResult<StudioMediaView>>;

public sealed class GetStudioMediaQueryHandler(
    IGameRepository games, IWorkspaceMemberships memberships, IGameMediaRepository media)
    : IRequestHandler<GetStudioMediaQuery, MediaResult<StudioMediaView>>
{
    public async Task<MediaResult<StudioMediaView>> Handle(GetStudioMediaQuery request,
        CancellationToken cancellationToken)
    {
        var game = await StudioMediaAccess.ReadableAsync(games, memberships, request.Subject, request.WorkspaceId,
            request.GameId, cancellationToken);
        var item = game is null ? null : await media.GetAsync(request.GameId, request.MediaId, cancellationToken);
        return item is null
            ? MediaOutcome.NotFound
            : MediaResult<StudioMediaView>.Ok(GameMediaViews.Studio(item, request.WorkspaceId,
                game!.Access.IsHidden));
    }
}
