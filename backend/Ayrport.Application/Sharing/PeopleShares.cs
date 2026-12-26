using System.Security.Cryptography;
using System.Text;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Jagveer.Platform.Runtime.SignIn;

namespace Ayrport.Application.Sharing;

/// <summary>
/// A named person's play grant, as the game's editors list it. <see cref="Id"/> is opaque; editors
/// revoke by it. It never names the account, so nobody learns whom an address belongs to.
/// </summary>
public sealed record PersonShareView(Guid Id, string Email, DateTimeOffset? ExpiresAt);

public enum InvitationStatus { Pending, Accepted, Declined, Revoked, Expired }

/// <summary>
/// An invitation to play a game, as its editors list it: a pending one, or an expired one whose addressee asked for a
/// new one at <see cref="AskedAt"/>. The token is never shown again.
/// </summary>
public sealed record ShareInvitationView(Guid Id, string Email, InvitationStatus Status, string? InvitedBy,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? AccessExpiresAt, DateTimeOffset? AskedAt);

/// <summary>
/// The answer to creating a share invitation: the only time its token and link are shown. Without
/// <see cref="Emailed"/> nobody but the editor can tell the address about it.
/// </summary>
public sealed record CreatedShareInvitationView(Guid Id, string Email, InvitationStatus Status, string? InvitedBy,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? AccessExpiresAt, string Token, string Link,
    bool Emailed);

/// <summary>
/// A share invitation addressed to the signed-in person's verified email: pending, or expired. For an expired one
/// <see cref="AskedAt"/> is when they asked for a new one.
/// </summary>
public sealed record ReceivedShareInvitationView(Guid Id, Guid GameId, string GameTitle, string Email,
    InvitationStatus Status, string? InvitedBy, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt,
    DateTimeOffset? AccessExpiresAt, DateTimeOffset? AskedAt, string Kind = Publishing.PublicationKinds.Game);

/// <summary>What accepting gave the person: play access to the game, until <see cref="ExpiresAt"/> when set.</summary>
public sealed record AcceptedShareView(Guid GameId, DateTimeOffset? ExpiresAt, string Kind = Publishing.PublicationKinds.Game);

/// <summary>A named person's play grant, bound to their subject. <see cref="Email"/> is a label only.</summary>
public sealed record PersonGrant(Guid Id, Guid GameId, string Subject, string Email, DateTimeOffset? ExpiresAt)
{
    public bool IsActiveAt(DateTimeOffset now) => ExpiresAt is null || ExpiresAt > now;
}

/// <summary>
/// An invitation to play one game, addressed to an email address (lowercased). Accepting it needs its token and a
/// verified email that matches; it then grants play until <see cref="AccessExpiresAt"/>. Only the SHA-256 of the
/// token is stored.
/// </summary>
public sealed record ShareInvitation(
    Guid Id, Guid GameId, string Email, InvitationStatus Status, string TokenHash, DateTimeOffset? AccessExpiresAt,
    string InvitedBySubject, string? InvitedByName, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt,
    DateTimeOffset? RespondedAt, DateTimeOffset? AskedAt = null)
{
    /// <summary><see cref="InvitationStatus.Pending"/> past its expiry reads as expired.</summary>
    public InvitationStatus StatusAt(DateTimeOffset now) =>
        Status == InvitationStatus.Pending && now >= ExpiresAt ? InvitationStatus.Expired : Status;

    public bool IsLiveAt(DateTimeOffset now) => StatusAt(now) == InvitationStatus.Pending;

    /// <summary>Null while the invitation can still be answered.</summary>
    public ShareOutcome? ClosedAt(DateTimeOffset now) => StatusAt(now) switch
    {
        InvitationStatus.Pending => null,
        InvitationStatus.Expired => ShareOutcome.InvitationExpired,
        InvitationStatus.Revoked => ShareOutcome.InvitationRevoked,
        _ => ShareOutcome.InvitationAnswered
    };

    /// <summary>
    /// Null when the caller may answer. An unknown invitation, a wrong token, or one addressed to someone else
    /// without a matching token, is a plain 404: only the holder of the link learns why it doesn't fit them.
    /// </summary>
    public static ShareOutcome? RefusalFor(ShareInvitation? invitation, CallerIdentity caller, string? token,
        bool tokenRequired)
    {
        if (invitation is null)
            return ShareOutcome.NotFound;
        var hasToken = !string.IsNullOrEmpty(token);
        if (hasToken && !ShareInvitationTokens.Matches(token, invitation.TokenHash))
            return ShareOutcome.NotFound;
        if (caller.VerifiedEmail is not null &&
            string.Equals(invitation.Email, caller.VerifiedEmail, StringComparison.Ordinal))
            return tokenRequired && !hasToken ? ShareOutcome.LinkRequired : null;
        if (!hasToken)
            return ShareOutcome.NotFound;
        return caller.VerifiedEmail is null ? ShareOutcome.EmailNotVerified : ShareOutcome.RecipientMismatch;
    }

    public ShareInvitationView ToView(DateTimeOffset now) =>
        new(Id, Email, StatusAt(now), InvitedByName, CreatedAt, ExpiresAt, AccessExpiresAt, AskedAt);
}

/// <summary>
/// An invitation's token: 256 random bits, base64url, returned once with its link; only its SHA-256 is stored.
/// </summary>
public static class ShareInvitationTokens
{
    /// <summary>How long an invitation can be accepted.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    /// <summary>When an invitation of now ends: after its <see cref="Lifetime"/>, or earlier with the access it gives.</summary>
    public static DateTimeOffset End(DateTimeOffset now, DateTimeOffset? accessExpiresAt) =>
        accessExpiresAt is { } end && end < now + Lifetime ? end : now + Lifetime;

    /// <summary>
    /// How long after its end an invitation, or a share, is kept with its address. The addressee sees an expired
    /// invitation that long, to ask for a new one.
    /// </summary>
    public static readonly TimeSpan KeptAfterEnd = TimeSpan.FromDays(30);

    public const int MaxTokenLength = 128;

    public static bool Matches(string? token, string hash) =>
        token is { Length: > 0 and <= MaxTokenLength } && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(SecretTokens.Hash(token)), Encoding.ASCII.GetBytes(hash));

    /// <summary><c>&lt;App:PublicUrl&gt;/shares/{id}#token=…</c>: in the fragment, so it never reaches a server's logs.</summary>
    public static string Link(string publicUrl, Guid invitationId, string token) =>
        $"{publicUrl.TrimEnd('/')}/shares/{invitationId}#token={token}";
}

/// <summary>A share invitation with its game's title, as its recipient lists it.</summary>
public sealed record AddressedShareInvitation(ShareInvitation Invitation, string GameTitle,
    string Kind = Publishing.PublicationKinds.Game);

/// <summary>
/// A title a person may open because someone shared it with them. <see cref="SharedBy"/> is the name on the invitation
/// they accepted; null when it is gone or had none. <see cref="ExpiresAt"/> is when their access ends, if it does.
/// </summary>
public sealed record SharedTitleView(Guid GameId, string GameTitle, string Kind, string? SharedBy,
    DateTimeOffset? ExpiresAt);

/// <summary>
/// People shares and share invitations in PostgreSQL. Changes to one game's shares go through <see cref="LockAsync"/>,
/// which holds the game's row lock, so the share limit and an invitation's single use hold under concurrent requests.
/// </summary>
public interface IGameShareRepository
{
    Task<IReadOnlyList<PersonGrant>> ListGrantsAsync(Guid gameId, CancellationToken ct = default);

    /// <summary>The game's live pending invitations, and expired ones whose addressee asked for a new one.</summary>
    Task<IReadOnlyList<ShareInvitation>> ListOpenAsync(Guid gameId, DateTimeOffset now,
        CancellationToken ct = default);

    Task<ShareInvitation?> FindInvitationAsync(Guid invitationId, CancellationToken ct = default);

    /// <summary>Removes one of the game's people shares by its id; a no-op when it is gone already.</summary>
    Task DeleteGrantAsync(Guid gameId, Guid shareId, CancellationToken ct = default);

    /// <summary>
    /// Unanswered invitations to <paramref name="email"/> that end after <paramref name="endAfter"/>, for games that
    /// aren't retired.
    /// </summary>
    Task<IReadOnlyList<AddressedShareInvitation>> ListAddressedToAsync(string email, DateTimeOffset endAfter,
        CancellationToken ct = default);

    /// <summary>
    /// Titles <paramref name="subject"/> holds an active share of and that are published for more than their team, by
    /// title. A share of a title that is offline, retired or taken down stays out until the title is back.
    /// </summary>
    Task<IReadOnlyList<SharedTitleView>> ListSharedWithAsync(string subject, DateTimeOffset now,
        CancellationToken ct = default);

    /// <summary>
    /// Locks the game's row in a transaction. Null when the game doesn't exist or is retired. Changes apply on
    /// <see cref="IGameShareChange.CommitAsync"/>; disposing without committing rolls back.
    /// </summary>
    Task<IGameShareChange?> LockAsync(Guid gameId, CancellationToken ct = default);
}

/// <summary>One locked change to a game's people shares and share invitations.</summary>
public interface IGameShareChange : IAsyncDisposable
{
    string Title { get; }
    string Kind { get; }

    /// <summary>Active grants plus live pending invitations: what counts toward the game's share limit.</summary>
    Task<int> CountActiveAsync(DateTimeOffset now, CancellationToken ct = default);

    Task<PersonGrant?> GrantAsync(string subject, CancellationToken ct = default);

    /// <summary>The invitation as stored now, read under the lock; null when it isn't this game's.</summary>
    Task<ShareInvitation?> InvitationAsync(Guid invitationId, CancellationToken ct = default);

    /// <summary>Pending invitations to <paramref name="email"/> for this game, expired ones included.</summary>
    Task<IReadOnlyList<ShareInvitation>> PendingForAsync(string email, CancellationToken ct = default);

    /// <summary>Adds the grant, or for an existing one sets its expiry and label.</summary>
    Task<PersonGrant> UpsertGrantAsync(string subject, string email, DateTimeOffset? expiresAt,
        CancellationToken ct = default);

    void AddInvitation(ShareInvitation invitation);

    void SetInvitationStatus(Guid invitationId, InvitationStatus status, DateTimeOffset at, string? respondedBy);

    /// <summary>The addressee of an expired invitation asked for a new one.</summary>
    void AskAgain(Guid invitationId, DateTimeOffset at);

    /// <summary>Its link works again until <paramref name="expiresAt"/>.</summary>
    void Renew(Guid invitationId, DateTimeOffset expiresAt);

    /// <summary>Writes the changes so far, still inside the lock's transaction.</summary>
    Task FlushAsync(CancellationToken ct = default);

    Task CommitAsync(CancellationToken ct = default);
}

/// <summary>Limits on sharing one game with named people.</summary>
public static class ShareLimits
{
    /// <summary>Active grants plus live pending invitations per game.</summary>
    public const int MaxActive = 100;
}

/// <summary>Why a sharing request was refused; <see cref="ShareProblems"/> maps each to its code.</summary>
public enum ShareOutcome
{
    Ok, NotFound, Invalid, PlanRequired, ShareLimit, InvitationPending, InvitationAnswered, InvitationExpired,
    InvitationRevoked, LinkRequired, RecipientMismatch, EmailNotVerified
}

/// <summary>A sharing handler's answer, which the endpoint maps to a response or a problem.</summary>
public sealed record ShareResult<T>(ShareOutcome Outcome, T? Value = default, string? Message = null)
{
    public static ShareResult<T> Ok(T value) => new(ShareOutcome.Ok, value);

    public static ShareResult<T> Fail(ShareOutcome outcome, string message) => new(outcome, default, message);

    public static implicit operator ShareResult<T>(ShareOutcome outcome) => new(outcome);
}

/// <summary>The problem codes for sharing. Anything the caller may not see is a non-disclosing 404.</summary>
public static class ShareProblems
{
    public static (int Status, string Code, string Detail) For(ShareOutcome outcome, string? message) => outcome switch
    {
        ShareOutcome.Invalid => (400, "invalid-request",
            message ?? "Something in this request isn't valid. Check it and try again."),
        ShareOutcome.PlanRequired => (402, "publishing-plan-required",
            "This workspace needs a publishing plan to do this."),
        ShareOutcome.ShareLimit => (409, "share-limit-reached",
            $"A game can be shared with at most {ShareLimits.MaxActive} people at once, invitations included."),
        ShareOutcome.InvitationPending => (409, "invitation-pending",
            "An invitation to that address is already waiting. Withdraw it to send a new link."),
        ShareOutcome.InvitationAnswered => (409, "invitation-answered", "This invitation has already been answered."),
        ShareOutcome.InvitationExpired => (410, "invitation-expired", "This invitation has expired."),
        ShareOutcome.InvitationRevoked => (410, "invitation-revoked", "This invitation was withdrawn."),
        ShareOutcome.LinkRequired => (403, "invitation-link-required",
            "Open the invitation link you were sent to accept it."),
        ShareOutcome.RecipientMismatch => (403, "invitation-recipient-mismatch",
            "This invitation is for someone else. Sign in with the email address it was sent to."),
        ShareOutcome.EmailNotVerified => (403, "email-not-verified",
            "This invitation is for an email address. Sign in with an account whose email is verified."),
        _ => (404, "not-found", "This wasn't found. It may have been removed, or you may not have access to it.")
    };
}

/// <summary>
/// Who may manage a game's shares: a member of its workspace who isn't a Viewer. Creating access also needs the
/// workspace's publishing right; taking access away never does.
/// </summary>
internal static class ShareEditors
{
    public static async Task<ShareOutcome> CheckAsync(IGameRepository games, IWorkspaceMemberships memberships,
        IWorkspaceEntitlements? entitlements, TimeProvider clock, string subject, string workspaceId, Guid gameId,
        CancellationToken ct)
    {
        var game = await games.GetAsync(gameId, ct);
        if (game is null || game.Access.WorkspaceId != workspaceId)
            return ShareOutcome.NotFound;
        if (entitlements is null)
            return await StudioAccess.IsEditorAsync(memberships, workspaceId, subject, ct)
                ? ShareOutcome.Ok : ShareOutcome.NotFound;
        return await StudioAccess.CanPublishAsync(memberships, entitlements, clock, workspaceId, subject, ct) switch
        {
            AccessDecision.Allowed => ShareOutcome.Ok,
            AccessDecision.PublisherOffline => ShareOutcome.PlanRequired,
            _ => ShareOutcome.NotFound
        };
    }
}
