using Ayrport.Application.Access;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary>
/// <c>DELETE …/media/{mediaId}</c>: hides the image at once; the cleanup worker removes its files. Like
/// removing a release, this needs an editing role but no publishing plan. Deleting a ready image is a change to
/// the game's metadata.
/// </summary>
public sealed record DeleteGameMediaCommand(string? Subject, string WorkspaceId, Guid GameId, Guid MediaId, bool DraftOnly = false)
    : IRequest<MediaResult<bool>>;

public sealed class DeleteGameMediaCommandHandler(
    IGameRepository games, IWorkspaceMemberships memberships, IGameMediaRepository media, TimeProvider clock)
    : IRequestHandler<DeleteGameMediaCommand, MediaResult<bool>>
{
    public async Task<MediaResult<bool>> Handle(DeleteGameMediaCommand request, CancellationToken cancellationToken)
    {
        var game = await StudioMediaAccess.ReadableAsync(games, memberships, request.Subject, request.WorkspaceId,
            request.GameId, cancellationToken);
        if (game is null)
            return MediaOutcome.NotFound;
        if (game.Access.IsHidden)
            return MediaOutcome.Hidden;
        return await media.DeleteAsync(request.GameId, request.MediaId, clock.GetUtcNow(), request.DraftOnly, cancellationToken) switch
        {
            MediaChangeOutcome.PublishRequired => MediaOutcome.PublishRequired,
            MediaChangeOutcome.NotFound => MediaOutcome.NotFound,
            MediaChangeOutcome.Hidden => MediaOutcome.Hidden,
            MediaChangeOutcome.Conflict => MediaOutcome.Conflict,
            _ => MediaResult<bool>.Ok(true)
        };
    }
}
