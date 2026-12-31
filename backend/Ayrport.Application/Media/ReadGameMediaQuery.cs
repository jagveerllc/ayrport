using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary>Which byte route asked: the player's or the studio's.</summary>
public enum MediaReadRoute { Player, Studio }

/// <summary>A rendition the caller may read, and whether the response may be cached publicly.</summary>
public sealed record MediaReadGrant(Guid MediaId, GameMediaRendition Rendition, bool Public, int MaxAgeSeconds, bool Svg = false);

/// <summary>
/// Decides one rendition read. The player route has exactly the access of <c>GET /api/games/{gameId}</c>
/// with the same <paramref name="Preview"/>: audience, publication, a moderator's decision and the paid-through
/// boundary. A purchase isn't needed, because the pictures are what a paid title shows before it. The studio route requires
/// editing rights and a game that isn't hidden. Only the bytes of a game that is open to everyone are public.
/// </summary>
public sealed record ReadGameMediaQuery(
    MediaReadRoute Route, string? Subject, string? WorkspaceId, Guid GameId, Guid MediaId,
    string Rendition, bool Preview) : IRequest<MediaResult<MediaReadGrant>>;

public sealed class ReadGameMediaQueryHandler(
    GameReadService reads, IGameRepository games, IWorkspaceMemberships memberships, IGameMediaRepository media,
    IGameMediaStorage storage, TimeProvider clock)
    : IRequestHandler<ReadGameMediaQuery, MediaResult<MediaReadGrant>>
{
    public async Task<MediaResult<MediaReadGrant>> Handle(ReadGameMediaQuery request,
        CancellationToken cancellationToken)
    {
        if (!MediaRenditions.IsName(request.Rendition))
            return MediaOutcome.NotFound;
        var isPublic = false;
        var maxAge = 0;
        switch (request.Route)
        {
            case MediaReadRoute.Player:
                var read = await reads.ReadSampleAsync(request.GameId, request.Subject, request.Preview, toPlay: false, cancellationToken);
                if (read.Game is not { Kind: PublicationKinds.Game } title)
                    return MediaOutcome.NotFound;
                var now = clock.GetUtcNow();
                isPublic = !request.Preview && !title.Rating.IsMature &&
                    GameMediaAccess.IsPublic(read, now);
                maxAge = isPublic ? GameMediaAccess.PublicMaxAge(read.Entitlement!, now) : 0;
                break;
            case MediaReadRoute.Studio:
                var game = await StudioMediaAccess.ReadableAsync(games, memberships, request.Subject,
                    request.WorkspaceId ?? "", request.GameId, cancellationToken);
                if (game is null || game.Access.IsHidden)
                    return MediaOutcome.NotFound;
                break;
            default:
                return MediaOutcome.NotFound;
        }
        // Only Studio and an authorized editor preview can use artwork outside the live listing.
        var item = request is { Route: MediaReadRoute.Player, Preview: false }
            ? await media.GetLiveAsync(request.GameId, request.MediaId, cancellationToken)
            : await media.GetAsync(request.GameId, request.MediaId, cancellationToken);
        var rendition = item?.Status == GameMediaStatus.Ready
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
