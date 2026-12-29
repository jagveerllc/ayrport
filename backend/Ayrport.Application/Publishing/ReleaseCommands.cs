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
            .WithMessage("Select a release.");
}

public sealed class ActivateReleaseCommandHandler(
    IStudioGameStore store, IGameReleaseStore releases, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IGameLiveDetails live, IUnitOfWork unitOfWork, TimeProvider clock, StoryOptions? stories = null,
    CreatorMarket? market = null)
    : IRequestHandler<ActivateReleaseCommand, StudioResult<ActiveReleaseView>>
{
    public async Task<StudioResult<ActiveReleaseView>> Handle(ActivateReleaseCommand request,
        CancellationToken cancellationToken)
    {
        var game = await store.FindAsync(request.GameId, edit: true, cancellationToken);
        if (game is null || game.WorkspaceId != request.WorkspaceId || request.Subject is null ||
            game.Kind == PublicationKinds.Story && stories?.Uploads != true)
            return StudioOutcome.NotFound;
        if (request.Expected is { } expected && !expected.Matches(game))
            return StudioOutcome.Conflict;
        var permission = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, game.WorkspaceId,
            request.Subject, cancellationToken);
        if (permission != AccessDecision.Allowed)
            return StudioAccess.Refusal(permission);

        if (PublicationKinds.IsNative(game.Kind) && request.StateToken is null && request.Expected is null ||
            request.StateToken is { } token && token != GameExpectation.From(game).Token(game.Id))
            return StudioOutcome.Conflict;

        // A hidden game keeps its release until a moderator shows it again.
        if (game.IsHidden)
            return StudioOutcome.Hidden;

        var release = await releases.FindReleaseAsync(game.Id, request.ReleaseId!.Value, validatedOnly: true,
            edit: false, cancellationToken);
        if (release is null)
            return StudioOutcome.ReleaseNotFound;

        // Grants follow the title. Never change what an existing buyer receives until
        // Accounts has approved this exact edition for the owner and title. Keep the
        // prior build active (and exempt from retention) during review or an outage.
        if (game.CreatorSale && game.ActiveReleaseId != release.Id)
        {
            if (market is null || !market.Enabled(game.Id) || market.Product != game.CreatorProduct)
                throw new RuleException(409, "This title needs a license, and sales are off here. Its active release can’t be changed until they are on again.");
            if (await memberships.GetAsync(game.WorkspaceId, request.Subject, cancellationToken)
                    is not { Role: WorkspaceRole.Owner } owner ||
                owner.WorkspaceId != game.WorkspaceId || owner.Subject != request.Subject)
                throw new RuleException(403, "Only an owner of the workspace can change the active release of a title that is sold.");
            if (await market.Bindings.SampleIssueAsync(game.Id, release.Id, game.Kind,
                live: false, cancellationToken) is { } issue)
                throw new RuleException(400, issue);
            var approval = await market.SendAsync(game, request.Subject, "sale", null, null, 0,
                cancellationToken, release.Id);
            if (approval.State != "approved" || approval.Version != release.Id.ToString() ||
                approval.Label != game.Title)
                throw new RuleException(409, "Submit this release in Sales and tips and wait for approval before activating it.");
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
        if (previous is { } inactive && inactive != release.Id)
            await releases.DeactivateAsync(inactive, now, cancellationToken);
        if (!(await transaction.CommitAsync(SaveConflict.None, cancellationToken)).IsSaved)
            return StudioOutcome.Conflict;
        if (game.CreatorProduct is not null && previous != release.Id && market is not null)
            await market.FlushAsync(game.Id, cancellationToken);
        return StudioResult<ActiveReleaseView>.Ok(new ActiveReleaseView(game.Id, release.Id, game.IsPublished,
            game.IsHidden));
    }
}
