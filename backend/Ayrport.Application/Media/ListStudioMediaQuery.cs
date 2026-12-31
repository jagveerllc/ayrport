using Ayrport.Application.Access;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/works/{workId}/media</c>: every image that isn't deleted, with its
/// processing status, for a non-Viewer member of the owning workspace. No publishing plan is needed.
/// </summary>
public sealed record ListStudioMediaQuery(string? Subject, string WorkspaceId, Guid WorkId)
    : IRequest<MediaResult<StudioMediaListView>>;

public sealed class ListStudioMediaQueryHandler(
    IWorkRepository works, IWorkspaceMemberships memberships, IWorkMediaRepository media)
    : IRequestHandler<ListStudioMediaQuery, MediaResult<StudioMediaListView>>
{
    public async Task<MediaResult<StudioMediaListView>> Handle(ListStudioMediaQuery request,
        CancellationToken cancellationToken)
    {
        var work = await StudioMediaAccess.ReadableAsync(works, memberships, request.Subject, request.WorkspaceId,
            request.WorkId, cancellationToken);
        if (work is null)
            return MediaOutcome.NotFound;
        var items = await media.ListAsync(request.WorkId, cancellationToken);
        return MediaResult<StudioMediaListView>.Ok(new(
            items.Select(item => WorkMediaViews.Studio(item, request.WorkspaceId, work.Access.IsHidden))
                .ToList(),
            MediaLimitsView.Current));
    }
}
