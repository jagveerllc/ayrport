using Ayrport.Domain.Access;

namespace Ayrport.Application.Access;

public enum AccessDecision
{
    Allowed,
    SignInRequired,
    NotFound,
    PublisherOffline,
    /// <summary>Everyone could play it once; its publisher took it offline or may no longer publish.</summary>
    TitleOffline,
    DownloadLimit,
    Forbidden
}

/// <summary>
/// Pure policy shared by catalog, launch, delivery and publication handlers. Those handlers must
/// fetch current entitlement and membership and apply this policy at every protected boundary.
/// </summary>
public static class WorkAccess
{
    public static AccessDecision CanPublish(
        string workspaceId, string? subject, WorkspaceMembership? membership, PublishingEntitlement? entitlement,
        DateTimeOffset now)
    {
        if (subject is null || membership?.WorkspaceId != workspaceId || membership.Subject != subject)
            return AccessDecision.NotFound;
        if (membership.Role == WorkspaceRole.Viewer)
            return AccessDecision.Forbidden;
        return entitlement?.WorkspaceId == workspaceId && entitlement.IsActiveAt(now)
            ? AccessDecision.Allowed
            : AccessDecision.PublisherOffline;
    }

    public static AccessDecision CanPlay(
        WorkSnapshot work, PublishingEntitlement? ownerEntitlement, PlayerContext player,
        DateTimeOffset now, bool preview = false)
    {
        // An operator can still open what a moderator hid, to judge an appeal.
        var hidden = work.IsHidden || work.Audience.IsOpen() && !player.SeesMaker && !preview;
        if (hidden && !player.IsOperator || !work.HasValidatedRelease && !(preview && work.HasVersion))
            return AccessDecision.NotFound;
        if (ownerEntitlement?.WorkspaceId != work.WorkspaceId || !ownerEntitlement.IsActiveAt(now))
            return AccessDecision.PublisherOffline;

        var member = player.Subject is not null &&
            player.OwningWorkspaceMembership is { } membership &&
            membership.WorkspaceId == work.WorkspaceId &&
            membership.Subject == player.Subject
                ? membership
                : null;

        // A validated draft may be previewed by its publisher collaborators only.
        if (preview)
            return member is { Role: not WorkspaceRole.Viewer }
                ? AccessDecision.Allowed
                : AccessDecision.NotFound;
        if (!work.IsPublished)
            return AccessDecision.NotFound;

        if (work.Audience.IsOpen())
            return AccessDecision.Allowed;

        if (member is { Role: not WorkspaceRole.Viewer })
            return AccessDecision.Allowed;
        if (work.Audience == WorkAudience.Team)
            return member is not null ? AccessDecision.Allowed : AccessDecision.NotFound;
        if (work.Audience == WorkAudience.People)
        {
            var grant = player.PersonGrant;
            return player.Subject is not null && grant?.WorkId == work.Id &&
                   grant.Subject == player.Subject && grant.IsActiveAt(now)
                ? AccessDecision.Allowed
                : AccessDecision.NotFound;
        }
        return AccessDecision.NotFound;
    }
}
