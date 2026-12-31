using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary>Which byte route asked: the player's or the studio's.</summary>
public enum MediaReadRoute { Player, Studio }

/// <summary>A rendition the caller may read, and whether the response may be cached publicly.</summary>
public sealed record MediaReadGrant(Guid MediaId, WorkMediaRendition Rendition, bool Public, int MaxAgeSeconds, bool Svg = false);

/// <summary>
/// Decides one rendition read. The player route has exactly the access of <c>GET /api/works/{workId}</c>
/// with the same <paramref name="Preview"/>: audience, publication, a moderator's decision and the paid-through
/// boundary. A purchase isn't needed, because the pictures are what a paid title shows before it. The studio route requires
/// editing rights and a work that isn't hidden. Only the bytes of a work that is open to everyone are public.
/// </summary>
public sealed record ReadWorkMediaQuery(
    MediaReadRoute Route, string? Subject, string? WorkspaceId, Guid WorkId, Guid MediaId,
    string Rendition, bool Preview) : IRequest<MediaResult<MediaReadGrant>>;

public sealed class ReadWorkMediaQueryHandler(
    WorkReadService reads, IWorkRepository works, IWorkspaceMemberships memberships, IWorkMediaRepository media,
    IWorkMediaStorage storage, TimeProvider clock)
    : IRequestHandler<ReadWorkMediaQuery, MediaResult<MediaReadGrant>>
{
    public async Task<MediaResult<MediaReadGrant>> Handle(ReadWorkMediaQuery request,
        CancellationToken cancellationToken)
    {
        if (!MediaRenditions.IsName(request.Rendition))
            return MediaOutcome.NotFound;
        var isPublic = false;
        var maxAge = 0;
        switch (request.Route)
        {
            case MediaReadRoute.Player:
                var read = await reads.ReadSampleAsync(request.WorkId, request.Subject, request.Preview, toPlay: false, cancellationToken);
                if (read.Work is not { } title)
                    return MediaOutcome.NotFound;
                var now = clock.GetUtcNow();
                isPublic = !request.Preview && !title.Rating.IsMature &&
                    WorkMediaAccess.IsPublic(read, now);
                maxAge = isPublic ? WorkMediaAccess.PublicMaxAge(read.Entitlement!, now) : 0;
                break;
            case MediaReadRoute.Studio:
                var work = await StudioMediaAccess.ReadableAsync(works, memberships, request.Subject,
                    request.WorkspaceId ?? "", request.WorkId, cancellationToken);
                if (work is null || work.Access.IsHidden)
                    return MediaOutcome.NotFound;
                break;
            default:
                return MediaOutcome.NotFound;
        }
        // Only Studio and an authorized editor preview can use artwork outside the live listing.
        var item = request is { Route: MediaReadRoute.Player, Preview: false }
            ? await media.GetLiveAsync(request.WorkId, request.MediaId, cancellationToken)
            : await media.GetAsync(request.WorkId, request.MediaId, cancellationToken);
        var rendition = item?.Status == WorkMediaStatus.Ready
            ? item.Renditions.FirstOrDefault(r => r.Name == request.Rendition)
            : null;
        if (rendition is null)
            return MediaOutcome.NotFound;
        if (!storage.CanRead)
            return MediaOutcome.Unavailable;
        return MediaResult<MediaReadGrant>.Ok(new(request.MediaId, rendition, isPublic, maxAge,
            request.Rendition == "full" && item!.SourceFormat.IsSvg()));
    }
}
