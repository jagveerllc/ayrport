using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Access;

/// <summary>The artifacts that operators chose for the first page.</summary>
public interface IFeaturedTitles
{
    Task<bool> HasAsync(Guid workId, CancellationToken ct = default);

    Task SetAsync(Guid workId, bool featured, CancellationToken ct = default);
}

public enum FeatureOutcome
{
    Done,
    NotFound,
    NotFeaturable
}

/// <summary>
/// <c>PUT</c> (choose) or <c>DELETE</c> (take out) <c>/api/works/{workId}/featured</c>, for operators; not found for
/// anyone else. A choice stays when the title goes offline: the first page lists only what the catalog does.
/// </summary>
public sealed record FeatureTitleCommand(string? Subject, Guid WorkId, bool Featured) : IRequest<FeatureOutcome>;

public sealed class FeatureTitleCommandHandler(WorkReadService access, IWorkMediaRepository media,
    IFeaturedTitles titles, OperatorOptions operators, AdministrationOptions administration)
    : IRequestHandler<FeatureTitleCommand, FeatureOutcome>
{
    public async Task<FeatureOutcome> Handle(FeatureTitleCommand request, CancellationToken cancellationToken)
    {
        if (administration.Enabled || !operators.IsOperator(request.Subject)) return FeatureOutcome.NotFound;
        if (request.Featured)
        {
            var read = await access.ReadNoticeAsync(request.WorkId, request.Subject, cancellationToken);
            if (read.Work is not { } work) return FeatureOutcome.NotFound;
            if (work.Access is not { Audience: WorkAudience.Public, IsHidden: false } || work.Rating.IsMature ||
                !await HasPictureAsync(request.WorkId, cancellationToken))
                return FeatureOutcome.NotFeaturable;
        }
        await titles.SetAsync(request.WorkId, request.Featured, cancellationToken);
        return FeatureOutcome.Done;
    }

    private async Task<bool> HasPictureAsync(Guid workId, CancellationToken ct) =>
        SelectionEligibility.HasPicture((await media.ListLiveAsync([workId], ct))[workId]);
}
