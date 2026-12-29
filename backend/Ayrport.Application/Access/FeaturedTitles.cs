using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Access;

/// <summary>The games and stories that operators chose for the first page.</summary>
public interface IFeaturedTitles
{
    Task<bool> HasAsync(Guid gameId, CancellationToken ct = default);

    Task SetAsync(Guid gameId, bool featured, CancellationToken ct = default);
}

public enum FeatureOutcome
{
    Done,
    NotFound,
    NotFeaturable
}

/// <summary>
/// <c>PUT</c> (choose) or <c>DELETE</c> (take out) <c>/api/games/{gameId}/featured</c>, for operators; not found for
/// anyone else. A choice stays when the title goes offline: the first page lists only what the catalog does.
/// </summary>
public sealed record FeatureTitleCommand(string? Subject, Guid GameId, bool Featured) : IRequest<FeatureOutcome>;

public sealed class FeatureTitleCommandHandler(GameReadService access, IGameMediaRepository media,
    IFeaturedTitles titles, OperatorOptions operators, AdministrationOptions administration)
    : IRequestHandler<FeatureTitleCommand, FeatureOutcome>
{
    public async Task<FeatureOutcome> Handle(FeatureTitleCommand request, CancellationToken cancellationToken)
    {
        if (administration.Enabled || !operators.IsOperator(request.Subject)) return FeatureOutcome.NotFound;
        if (request.Featured)
        {
            var read = await access.ReadNoticeAsync(request.GameId, request.Subject, cancellationToken);
            if (read.Game is not { } game) return FeatureOutcome.NotFound;
            if (game.Access is not { Audience: GameAudience.Public, IsHidden: false } || game.Rating.IsMature ||
                PublicationKinds.IsNative(game.Kind) || !await HasPictureAsync(request.GameId, cancellationToken))
                return FeatureOutcome.NotFeaturable;
        }
        await titles.SetAsync(request.GameId, request.Featured, cancellationToken);
        return FeatureOutcome.Done;
    }

    private async Task<bool> HasPictureAsync(Guid gameId, CancellationToken ct) =>
        SelectionEligibility.HasPicture((await media.ListLiveAsync([gameId], ct))[gameId]);
}
