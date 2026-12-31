using Ayrport.Application.Access;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary>
/// <c>DELETE …/media/{mediaId}</c>: hides the image at once; the cleanup worker removes its files. The cover isn't found: it goes with its version. Like
/// removing a release, this needs an editing role but no publishing plan. Deleting a ready image is a change to
/// the work's metadata.
/// </summary>
public sealed record DeleteWorkMediaCommand(string? Subject, string WorkspaceId, Guid WorkId, Guid MediaId, bool DraftOnly = false)
    : IRequest<MediaResult<bool>>;

public sealed class DeleteWorkMediaCommandHandler(
    IWorkRepository works, IWorkspaceMemberships memberships, IWorkMediaRepository media, TimeProvider clock)
    : IRequestHandler<DeleteWorkMediaCommand, MediaResult<bool>>
{
    public async Task<MediaResult<bool>> Handle(DeleteWorkMediaCommand request, CancellationToken cancellationToken)
    {
        var work = await StudioMediaAccess.ReadableAsync(works, memberships, request.Subject, request.WorkspaceId,
            request.WorkId, cancellationToken);
        if (work is null)
            return MediaOutcome.NotFound;
        if (work.Access.IsHidden)
            return MediaOutcome.Hidden;
        return await media.DeleteAsync(request.WorkId, request.MediaId, clock.GetUtcNow(), request.DraftOnly, cancellationToken) switch
        {
            MediaChangeOutcome.PublishRequired => MediaOutcome.PublishRequired,
            MediaChangeOutcome.NotFound => MediaOutcome.NotFound,
            MediaChangeOutcome.Hidden => MediaOutcome.Hidden,
            MediaChangeOutcome.Conflict => MediaOutcome.Conflict,
            _ => MediaResult<bool>.Ok(true)
        };
    }
}
