using Ayrport.Application.Access;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary><c>GET …/media/{mediaId}</c>: one image, which the studio polls until it is ready or failed.</summary>
public sealed record GetStudioMediaQuery(string? Subject, string WorkspaceId, Guid WorkId, Guid MediaId)
    : IRequest<MediaResult<StudioMediaView>>;

public sealed class GetStudioMediaQueryHandler(
    IWorkRepository works, IWorkspaceMemberships memberships, IWorkMediaRepository media)
    : IRequestHandler<GetStudioMediaQuery, MediaResult<StudioMediaView>>
{
    public async Task<MediaResult<StudioMediaView>> Handle(GetStudioMediaQuery request,
        CancellationToken cancellationToken)
    {
        var work = await StudioMediaAccess.ReadableAsync(works, memberships, request.Subject, request.WorkspaceId,
            request.WorkId, cancellationToken);
        var item = work is null ? null : await media.GetAsync(request.WorkId, request.MediaId, cancellationToken);
        return item is null
            ? MediaOutcome.NotFound
            : MediaResult<StudioMediaView>.Ok(WorkMediaViews.Studio(item, request.WorkspaceId,
                work!.Access.IsHidden));
    }
}
