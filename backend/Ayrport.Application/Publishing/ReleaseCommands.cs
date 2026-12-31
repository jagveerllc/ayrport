using System.Data;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Contracts.Problems;
using MediatR;

namespace Ayrport.Application.Publishing;

public sealed record ActiveReleaseView(Guid GameId, Guid ReleaseId, bool IsPublished, bool IsHidden);

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/games/{gameId}/active-release</c>: an editor of a workspace that may publish
/// makes one of the game's validated releases the one players get. Ownership comes from the game's row; the path's
/// workspace is only a consistency check, never the authority for an entitlement lookup. A title that a moderator hid takes no
/// new active bytes.
/// <see cref="ReleaseId"/> is null when the request had no body.
/// </summary>
public sealed record ActivateReleaseCommand(string? Subject, string WorkspaceId, Guid GameId, Guid? ReleaseId,
    GameExpectation? Expected = null, string? StateToken = null)
    : IRequest<StudioResult<ActiveReleaseView>>;

public sealed class ActivateReleaseCommandValidator : AbstractValidator<ActivateReleaseCommand>
{
    public ActivateReleaseCommandValidator() =>
        RuleFor(x => x.ReleaseId).Must(id => id is { } value && value != Guid.Empty)
            .WithMessage("Choose a version.");
}

public sealed class ActivateReleaseCommandHandler(
    IStudioGameStore store, IGameReleaseStore releases, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IGameLiveDetails live, IUnitOfWork unitOfWork, TimeProvider clock,
    CreatorMarket? market = null, TitleSales? sales = null)
    : IRequestHandler<ActivateReleaseCommand, StudioResult<ActiveReleaseView>>
{
    public async Task<StudioResult<ActiveReleaseView>> Handle(ActivateReleaseCommand request,
        CancellationToken cancellationToken)
    {
        var game = await store.FindAsync(request.GameId, edit: true, cancellationToken);
        if (game is null || game.WorkspaceId != request.WorkspaceId || request.Subject is null ||
            game.Kind != PublicationKinds.Game)
            return StudioOutcome.NotFound;
        if (request.Expected is { } expected && !expected.Matches(game))
            return StudioOutcome.Conflict;
        var permission = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, game.WorkspaceId,
            request.Subject, cancellationToken);
        if (permission != AccessDecision.Allowed)
            return StudioAccess.Refusal(permission);

        if (request.StateToken is { } token && token != GameExpectation.From(game).Token(game.Id))
            return StudioOutcome.Conflict;

        // A hidden game keeps its release until a moderator shows it again.
        if (game.IsHidden)
            return StudioOutcome.Hidden;

        var release = await releases.FindReleaseAsync(game.Id, request.ReleaseId!.Value, validatedOnly: true,
            edit: false, cancellationToken);
        if (release?.ArtifactJson is null)
            return StudioOutcome.ReleaseNotFound;
        if (game.IsPublished && game.Rating.IsMature && !ArtifactProfile.IsGameOrStory(release.ArtifactJson))
            return StudioOutcome.GeneralOnly;

        // What people bought follows the title. Once a review approved a release, they get no other that it hasn't
        // approved. The prior one stays active, and exempt from retention, during a review or an outage.
        var activatePreviews = false;
        if (game.CreatorSale && game.FirstPublishedAt is not null && game.ActiveReleaseId != release.Id)
        {
            if (sales is null || market is null) return StudioOutcome.NotFound;
            await sales.RequireOwnerAsync(game, request.Subject,
                "Only an owner of the workspace can publish another version of a paid title.", cancellationToken);
            if (await market.Bindings.SampleIssueAsync(game.Id, release.Id, game.Kind,
                live: false, cancellationToken) is { } issue)
                throw new RuleException(400, issue);
            var approved = (await sales.ReadAsync(game, request.Subject, cancellationToken)).Approved;
            activatePreviews = true;
            if (approved != release.Id.ToString())
                throw new RuleException(409,
                    "People may have bought this title, so a new version needs a review first. Send it for review, and publish it once it is approved.");
        }
        // One transaction, the release claimed first: a retention pass removing inactive releases either removed it
        // already (it is gone, as for any removed release) or waits and then passes it by, so the game never gets an
        // active release the pass invalidated. The previous one's inactive-release clock starts with the change.
        await using var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken);
        if (!await releases.ClaimReleaseAsync(game.Id, release.Id, cancellationToken))
            return StudioOutcome.ReleaseNotFound;
        var previous = game.ActiveReleaseId;
        var now = clock.GetUtcNow();
        game.ActiveReleaseId = release.Id;
        game.UpdatedAt = now;
        await live.GoLiveAsync(game.Id, cancellationToken);
        if (!(await unitOfWork.SaveAsync(SaveConflict.Concurrency, cancellationToken)).IsSaved)
            return StudioOutcome.Conflict;
        // The title write also locks out manual slot changes and moderation until commit.
        if (activatePreviews && !await releases.BindApprovedPreviewsAsync(game.Id, release.Id, now, cancellationToken))
            throw new RuleException(409, "Check the approved previews. Retired names cannot be reused and at most 20 slots can be open.");
        if (previous is { } inactive && inactive != release.Id)
            await releases.DeactivateAsync(inactive, now, cancellationToken);
        if (!(await transaction.CommitAsync(SaveConflict.None, cancellationToken)).IsSaved)
            return StudioOutcome.Conflict;
        if (game.CreatorProduct is not null && previous != release.Id && market is not null)
            await market.FlushAsync(game.Id, cancellationToken);
        if (previous != release.Id && sales is not null)
            await sales.FollowAsync(game, request.Subject, priceOnly: false, cancellationToken);
        return StudioResult<ActiveReleaseView>.Ok(new ActiveReleaseView(game.Id, release.Id, game.IsPublished,
            game.IsHidden));
    }
}
