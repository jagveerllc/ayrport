using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using FluentValidation;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ayrport.Application.Sharing;

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/games/{gameId}/people</c>: the game's people shares, for its editors.
/// A share made by email shows its address and never the person's subject.
/// </summary>
public sealed record ListPeopleSharesQuery(string Subject, string WorkspaceId, Guid GameId)
    : IRequest<ShareResult<IReadOnlyList<PersonShareView>>>;

public sealed class ListPeopleSharesQueryHandler(
    IGameRepository games, IWorkspaceMemberships memberships, IGameShareRepository shares, TimeProvider clock)
    : IRequestHandler<ListPeopleSharesQuery, ShareResult<IReadOnlyList<PersonShareView>>>
{
    public async Task<ShareResult<IReadOnlyList<PersonShareView>>> Handle(ListPeopleSharesQuery request,
        CancellationToken cancellationToken)
    {
        var allowed = await ShareEditors.CheckAsync(games, memberships, null, clock, request.Subject,
            request.WorkspaceId, request.GameId, cancellationToken);
        if (allowed != ShareOutcome.Ok)
            return allowed;
        var grants = await shares.ListGrantsAsync(request.GameId, cancellationToken);
        return ShareResult<IReadOnlyList<PersonShareView>>.Ok(grants
            .OrderBy(g => g.Email, StringComparer.Ordinal)
            .Select(g => new PersonShareView(g.Id, g.Email, g.ExpiresAt))
            .ToList());
    }
}

/// <summary>
/// <c>DELETE /api/workspaces/{workspaceId}/games/{gameId}/people/{shareId}</c>: ends a person's access at once.
/// Taking access away needs an editing role but no publishing plan. An unknown share is already gone (204).
/// </summary>
public sealed record RevokePeopleShareCommand(string Caller, string WorkspaceId, Guid GameId, Guid ShareId)
    : IRequest<ShareResult<bool>>;

public sealed class RevokePeopleShareCommandHandler(
    IGameRepository games, IWorkspaceMemberships memberships, IGameShareRepository shares, TimeProvider clock)
    : IRequestHandler<RevokePeopleShareCommand, ShareResult<bool>>
{
    public async Task<ShareResult<bool>> Handle(RevokePeopleShareCommand request, CancellationToken cancellationToken)
    {
        var allowed = await ShareEditors.CheckAsync(games, memberships, null, clock, request.Caller,
            request.WorkspaceId, request.GameId, cancellationToken);
        if (allowed != ShareOutcome.Ok)
            return allowed;
        await shares.DeleteGrantAsync(request.GameId, request.ShareId, cancellationToken);
        return ShareResult<bool>.Ok(true);
    }
}

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/games/{gameId}/people/invitations</c>: the game's pending share
/// invitations, for its editors, and the expired ones whose addressee asked for a new one. Tokens are never shown again.
/// </summary>
public sealed record ListShareInvitationsQuery(string Caller, string WorkspaceId, Guid GameId)
    : IRequest<ShareResult<IReadOnlyList<ShareInvitationView>>>;

public sealed class ListShareInvitationsQueryHandler(
    IGameRepository games, IWorkspaceMemberships memberships, IGameShareRepository shares, TimeProvider clock)
    : IRequestHandler<ListShareInvitationsQuery, ShareResult<IReadOnlyList<ShareInvitationView>>>
{
    public async Task<ShareResult<IReadOnlyList<ShareInvitationView>>> Handle(ListShareInvitationsQuery request,
        CancellationToken cancellationToken)
    {
        var allowed = await ShareEditors.CheckAsync(games, memberships, null, clock, request.Caller,
            request.WorkspaceId, request.GameId, cancellationToken);
        if (allowed != ShareOutcome.Ok)
            return allowed;
        var now = clock.GetUtcNow();
        var open = await shares.ListOpenAsync(request.GameId, now, cancellationToken);
        return ShareResult<IReadOnlyList<ShareInvitationView>>.Ok(open.Select(i => i.ToView(now)).ToList());
    }
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/games/{gameId}/people/invitations</c>: shares the game with an email
/// address, by a link that Accounts emails to it and the editor can pass on too. Whether or not the address has an account,
/// the answer is the same (201 with the link, shown once), and no directory is asked: a person who signs in with that
/// verified address and opens the link gets play access. One pending invitation per address and game; seven days, or until the access ends; single use.
/// </summary>
public sealed record CreateShareInvitationCommand(CallerIdentity Caller, string WorkspaceId, Guid GameId,
    string? Email, DateTimeOffset? AccessExpiresAt) : IRequest<ShareResult<CreatedShareInvitationView>>;

public sealed class CreateShareInvitationCommandValidator : AbstractValidator<CreateShareInvitationCommand>
{
    public CreateShareInvitationCommandValidator()
    {
        RuleFor(x => x.Email).Must(PersonText.IsEmail).WithMessage("The email address isn't valid.");
    }
}

public sealed class CreateShareInvitationCommandHandler(
    IGameRepository games, IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements,
    IGameShareRepository shares, EmailClient emails, AppInstance app, TimeProvider clock,
    ILogger<CreateShareInvitationCommandHandler> logger)
    : IRequestHandler<CreateShareInvitationCommand, ShareResult<CreatedShareInvitationView>>
{
    public async Task<ShareResult<CreatedShareInvitationView>> Handle(CreateShareInvitationCommand request,
        CancellationToken cancellationToken)
    {
        var caller = request.Caller;
        var allowed = await ShareEditors.CheckAsync(games, memberships, entitlements, clock, caller.Subject,
            request.WorkspaceId, request.GameId, cancellationToken);
        if (allowed != ShareOutcome.Ok)
            return allowed;
        var now = clock.GetUtcNow();
        if (request.AccessExpiresAt <= now)
            return ShareResult<CreatedShareInvitationView>.Fail(ShareOutcome.Invalid,
                "The share must end in the future.");
        var email = PersonText.NormalizeEmail(request.Email!);

        await using var change = await shares.LockAsync(request.GameId, cancellationToken);
        if (change is null)
            return ShareOutcome.NotFound;
        var pending = await change.PendingForAsync(email, cancellationToken);
        if (pending.Any(i => i.IsLiveAt(now)))
            return ShareOutcome.InvitationPending;
        // Retire an expired one first: one pending invitation per address and game is a unique index.
        foreach (var expired in pending)
            change.SetInvitationStatus(expired.Id, InvitationStatus.Expired, now, null);
        if (pending.Count > 0)
            await change.FlushAsync(cancellationToken);
        if (await change.CountActiveAsync(now, cancellationToken) >= ShareLimits.MaxActive)
            return ShareOutcome.ShareLimit;

        var token = SecretTokens.Create("");
        var invitation = new ShareInvitation(Guid.NewGuid(), request.GameId, email, InvitationStatus.Pending,
            SecretTokens.Hash(token), request.AccessExpiresAt, caller.Subject, caller.Name, now,
            ShareInvitationTokens.End(now, request.AccessExpiresAt), null);
        change.AddInvitation(invitation);
        await change.CommitAsync(cancellationToken);
        logger.LogInformation("Share invitation {Invitation} to play game {GameId} created", invitation.Id,
            request.GameId);
        var link = ShareInvitationTokens.Link(app.PublicUrl, invitation.Id, token);
        return ShareResult<CreatedShareInvitationView>.Ok(new(invitation.Id, email, invitation.Status,
            invitation.InvitedByName, invitation.CreatedAt, invitation.ExpiresAt, invitation.AccessExpiresAt, token,
            link, await EmailAsync(invitation, change.Title, link, cancellationToken)));
    }

    /// <summary>The invitation works without its email, which is then the editor's to replace. The log has no address.</summary>
    private async Task<bool> EmailAsync(ShareInvitation invitation, string title, string link, CancellationToken ct)
    {
        try
        {
            return await emails.InviteAsync(
                new(invitation.InvitedBySubject, invitation.Email, title, link, $"share-{invitation.Id:N}"), ct);
        }
        catch (ProblemException problem)
        {
            logger.LogWarning("The email of share invitation {Invitation} wasn't sent ({Reason}); its sender has the link",
                invitation.Id, problem.Code);
            return false;
        }
    }
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/games/{gameId}/people/invitations/{invitationId}/renew</c>: an expired
/// invitation can be accepted for seven more days, with the link that was sent. It needs what creating one needs.
/// </summary>
public sealed record RenewShareInvitationCommand(string Caller, string WorkspaceId, Guid GameId, Guid InvitationId)
    : IRequest<ShareResult<ShareInvitationView>>;

public sealed class RenewShareInvitationCommandHandler(
    IGameRepository games, IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements,
    IGameShareRepository shares, TimeProvider clock)
    : IRequestHandler<RenewShareInvitationCommand, ShareResult<ShareInvitationView>>
{
    public async Task<ShareResult<ShareInvitationView>> Handle(RenewShareInvitationCommand request,
        CancellationToken cancellationToken)
    {
        var allowed = await ShareEditors.CheckAsync(games, memberships, entitlements, clock, request.Caller,
            request.WorkspaceId, request.GameId, cancellationToken);
        if (allowed != ShareOutcome.Ok)
            return allowed;
        await using var change = await shares.LockAsync(request.GameId, cancellationToken);
        if (change is null)
            return ShareOutcome.NotFound;
        var invitation = await change.InvitationAsync(request.InvitationId, cancellationToken);
        if (invitation?.Status != InvitationStatus.Pending)
            return ShareOutcome.NotFound;
        var now = clock.GetUtcNow();
        if (invitation.AccessExpiresAt <= now)
            return ShareResult<ShareInvitationView>.Fail(ShareOutcome.Invalid,
                "The access that this invitation gives has ended. Create a new invitation link.");
        if (!invitation.IsLiveAt(now) && await change.CountActiveAsync(now, cancellationToken) >= ShareLimits.MaxActive)
            return ShareOutcome.ShareLimit;
        var expiresAt = ShareInvitationTokens.End(now, invitation.AccessExpiresAt);
        change.Renew(invitation.Id, expiresAt);
        await change.CommitAsync(cancellationToken);
        return ShareResult<ShareInvitationView>.Ok((invitation with { ExpiresAt = expiresAt, AskedAt = null }).ToView(now));
    }
}

/// <summary>
/// <c>DELETE /api/workspaces/{workspaceId}/games/{gameId}/people/invitations/{invitationId}</c>: an editor
/// withdraws a pending invitation; its link stops working at once. No publishing plan is needed.
/// </summary>
public sealed record WithdrawShareInvitationCommand(string Caller, string WorkspaceId, Guid GameId, Guid InvitationId)
    : IRequest<ShareResult<bool>>;

public sealed class WithdrawShareInvitationCommandHandler(
    IGameRepository games, IWorkspaceMemberships memberships, IGameShareRepository shares, TimeProvider clock)
    : IRequestHandler<WithdrawShareInvitationCommand, ShareResult<bool>>
{
    public async Task<ShareResult<bool>> Handle(WithdrawShareInvitationCommand request,
        CancellationToken cancellationToken)
    {
        var allowed = await ShareEditors.CheckAsync(games, memberships, null, clock, request.Caller,
            request.WorkspaceId, request.GameId, cancellationToken);
        if (allowed != ShareOutcome.Ok)
            return allowed;
        await using var change = await shares.LockAsync(request.GameId, cancellationToken);
        if (change is null)
            return ShareOutcome.NotFound;
        var invitation = await change.InvitationAsync(request.InvitationId, cancellationToken);
        if (invitation?.Status != InvitationStatus.Pending)
            return ShareOutcome.NotFound;
        change.SetInvitationStatus(invitation.Id, InvitationStatus.Revoked, clock.GetUtcNow(), request.Caller);
        await change.CommitAsync(cancellationToken);
        return ShareResult<bool>.Ok(true);
    }
}

/// <summary>
/// <c>GET /api/share-invitations</c>: pending share invitations addressed to the caller's verified email, and
/// those that expired in the last 30 days. Empty without a verified email.
/// </summary>
public sealed record ListMyShareInvitationsQuery(CallerIdentity Caller)
    : IRequest<IReadOnlyList<ReceivedShareInvitationView>>;

public sealed class ListMyShareInvitationsQueryHandler(IGameShareRepository shares, TimeProvider clock, CatalogOptions? catalog = null)
    : IRequestHandler<ListMyShareInvitationsQuery, IReadOnlyList<ReceivedShareInvitationView>>
{
    public async Task<IReadOnlyList<ReceivedShareInvitationView>> Handle(ListMyShareInvitationsQuery request,
        CancellationToken cancellationToken)
    {
        if (request.Caller.VerifiedEmail is not { } email)
            return [];
        var now = clock.GetUtcNow();
        var items = await shares.ListAddressedToAsync(email, now - ShareInvitationTokens.KeptAfterEnd, cancellationToken);
        return items.Where(a => catalog?.Enabled(a.Kind) != false)
            .Select(a => new ReceivedShareInvitationView(a.Invitation.Id, a.Invitation.GameId, a.GameTitle,
            a.Invitation.Email, a.Invitation.StatusAt(now), a.Invitation.InvitedByName, a.Invitation.CreatedAt,
            a.Invitation.ExpiresAt, a.Invitation.AccessExpiresAt, a.Invitation.AskedAt, a.Kind)).ToList();
    }
}

/// <summary><c>GET /api/me/shares</c>: the titles shared with the caller that they can open now.</summary>
public sealed record ListMySharesQuery(CallerIdentity Caller) : IRequest<IReadOnlyList<SharedTitleView>>;

public sealed class ListMySharesQueryHandler(IGameShareRepository shares, TimeProvider clock,
    CatalogOptions? catalog = null) : IRequestHandler<ListMySharesQuery, IReadOnlyList<SharedTitleView>>
{
    public async Task<IReadOnlyList<SharedTitleView>> Handle(ListMySharesQuery request,
        CancellationToken cancellationToken) =>
        (await shares.ListSharedWithAsync(request.Caller.Subject, clock.GetUtcNow(), cancellationToken))
        .Where(share => catalog?.Enabled(share.Kind) != false).ToList();
}

/// <summary>
/// <c>POST /api/share-invitations/{invitationId}/accept</c>: with the link's token, signed in with the verified
/// address it was sent to, the caller gets play access to the game, bound to their subject. Single use. An existing
/// share of theirs keeps the later of the two ends.
/// </summary>
public sealed record AcceptShareInvitationCommand(CallerIdentity Caller, Guid InvitationId, string? Token)
    : IRequest<ShareResult<AcceptedShareView>>;

public sealed class AcceptShareInvitationCommandValidator : AbstractValidator<AcceptShareInvitationCommand>
{
    public AcceptShareInvitationCommandValidator()
    {
        RuleFor(x => x.Token).MaximumLength(ShareInvitationTokens.MaxTokenLength);
    }
}

public sealed class AcceptShareInvitationCommandHandler(
    IGameShareRepository shares, TimeProvider clock, ILogger<AcceptShareInvitationCommandHandler> logger,
    CatalogOptions? catalog = null)
    : IRequestHandler<AcceptShareInvitationCommand, ShareResult<AcceptedShareView>>
{
    public async Task<ShareResult<AcceptedShareView>> Handle(AcceptShareInvitationCommand request,
        CancellationToken cancellationToken)
    {
        var caller = request.Caller;
        var found = await shares.FindInvitationAsync(request.InvitationId, cancellationToken);
        if (ShareInvitation.RefusalFor(found, caller, request.Token, tokenRequired: true) is { } refusal)
            return refusal;

        await using var change = await shares.LockAsync(found!.GameId, cancellationToken);
        if (change is null)
            return ShareOutcome.InvitationRevoked;
        if (catalog?.Enabled(change.Kind) == false)
            return ShareOutcome.NotFound;
        // Read again under the lock: a concurrent accept, decline or withdrawal decides first.
        var invitation = await change.InvitationAsync(found.Id, cancellationToken);
        var now = clock.GetUtcNow();
        if (invitation is null)
            return ShareOutcome.NotFound;
        if (invitation.ClosedAt(now) is { } closed)
            return closed;

        var existing = await change.GrantAsync(caller.Subject, cancellationToken);
        var expiresAt = invitation.AccessExpiresAt;
        if (existing is not null && existing.IsActiveAt(now) &&
            (existing.ExpiresAt is null || expiresAt is not null && existing.ExpiresAt > expiresAt))
            expiresAt = existing.ExpiresAt;
        var grant = await change.UpsertGrantAsync(caller.Subject, invitation.Email, expiresAt, cancellationToken);
        change.SetInvitationStatus(invitation.Id, InvitationStatus.Accepted, now, caller.Subject);
        await change.CommitAsync(cancellationToken);
        logger.LogInformation("Share invitation {Invitation} for game {GameId} accepted", invitation.Id, invitation.GameId);
        return ShareResult<AcceptedShareView>.Ok(new AcceptedShareView(grant.GameId, grant.ExpiresAt, change.Kind));
    }
}

/// <summary>
/// <c>POST /api/share-invitations/{invitationId}/decline</c>: the addressee turns it down. The token is optional,
/// but must match when given.
/// </summary>
public sealed record DeclineShareInvitationCommand(CallerIdentity Caller, Guid InvitationId, string? Token)
    : IRequest<ShareResult<bool>>;

public sealed class DeclineShareInvitationCommandValidator : AbstractValidator<DeclineShareInvitationCommand>
{
    public DeclineShareInvitationCommandValidator()
    {
        RuleFor(x => x.Token).MaximumLength(ShareInvitationTokens.MaxTokenLength);
    }
}

public sealed class DeclineShareInvitationCommandHandler(IGameShareRepository shares, TimeProvider clock)
    : IRequestHandler<DeclineShareInvitationCommand, ShareResult<bool>>
{
    public async Task<ShareResult<bool>> Handle(DeclineShareInvitationCommand request,
        CancellationToken cancellationToken)
    {
        var found = await shares.FindInvitationAsync(request.InvitationId, cancellationToken);
        if (ShareInvitation.RefusalFor(found, request.Caller, request.Token, tokenRequired: false) is { } refusal)
            return refusal;
        await using var change = await shares.LockAsync(found!.GameId, cancellationToken);
        if (change is null)
            return ShareOutcome.InvitationRevoked;
        var invitation = await change.InvitationAsync(found.Id, cancellationToken);
        var now = clock.GetUtcNow();
        if (invitation is null)
            return ShareOutcome.NotFound;
        if (invitation.ClosedAt(now) is { } closed)
            return closed;
        change.SetInvitationStatus(invitation.Id, InvitationStatus.Declined, now, request.Caller.Subject);
        await change.CommitAsync(cancellationToken);
        return ShareResult<bool>.Ok(true);
    }
}

/// <summary>
/// <c>POST /api/share-invitations/{invitationId}/ask</c>: the addressee of an expired invitation asks for a new one, and
/// the title's editors are told. Asking again changes nothing, and nor does asking for one that still works.
/// </summary>
public sealed record AskForInvitationCommand(CallerIdentity Caller, Guid InvitationId) : IRequest<ShareResult<bool>>;

public sealed class AskForInvitationCommandHandler(IGameShareRepository shares, TimeProvider clock)
    : IRequestHandler<AskForInvitationCommand, ShareResult<bool>>
{
    public async Task<ShareResult<bool>> Handle(AskForInvitationCommand request, CancellationToken cancellationToken)
    {
        var found = await shares.FindInvitationAsync(request.InvitationId, cancellationToken);
        if (ShareInvitation.RefusalFor(found, request.Caller, null, tokenRequired: false) is { } refusal)
            return refusal;
        await using var change = await shares.LockAsync(found!.GameId, cancellationToken);
        if (change is null)
            return ShareOutcome.InvitationRevoked;
        var invitation = await change.InvitationAsync(found.Id, cancellationToken);
        var now = clock.GetUtcNow();
        if (invitation is null)
            return ShareOutcome.NotFound;
        // Someone who took the invitation back isn't asked again.
        if (invitation.ClosedAt(now) is { } closed && closed != ShareOutcome.InvitationExpired)
            return closed;
        if (invitation.IsLiveAt(now) || invitation.AskedAt is not null)
            return ShareResult<bool>.Ok(true);
        change.AskAgain(invitation.Id, now);
        await change.CommitAsync(cancellationToken);
        return ShareResult<bool>.Ok(true);
    }
}
