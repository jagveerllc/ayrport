namespace Ayrport.Domain.Access;

public enum WorkspaceRole { Owner, Admin, Member, Viewer }

/// <summary>
/// Who may open a published title, from the fewest to the most. <see cref="Unlisted"/> is anyone with its link: no list,
/// search or recommendation has it.
/// </summary>
public enum WorkAudience { Private, People, Team, Unlisted, Public }

public static class WorkAudiences
{
    /// <summary>Anyone may open it, with or without an account.</summary>
    public static bool IsOpen(this WorkAudience audience) => audience is WorkAudience.Public or WorkAudience.Unlisted;
}

public sealed record WorkspaceMembership(string WorkspaceId, string Subject, WorkspaceRole Role);

/// <summary>The serving entitlement of the workspace that owns a work.</summary>
public sealed record PublishingEntitlement(
    string WorkspaceId, bool CanPublish, DateTimeOffset? PaidThrough, bool Suspended = false,
    IReadOnlyDictionary<string, int?>? Limits = null, bool Permanent = false)
{
    // PaidThrough is exclusive. Only an explicit permanent grant can omit the boundary.
    public bool IsActiveAt(DateTimeOffset now) => CanPublish && !Suspended && (Permanent ? PaidThrough is null : PaidThrough > now);

    public int? Limit(string key) => Limits is not null && Limits.TryGetValue(key, out var value) ? value : null;

    /// <summary>What the workspace's titles may send in a UTC calendar month, in MiB; null without a limit.</summary>
    public int? DeliveryLimitMb => Limit("monthly_delivery_mb");

    /// <summary>
    /// Whether they may still send anything in the month they sent <paramref name="usedBytes"/> in, up to
    /// <paramref name="times"/> the limit.
    /// </summary>
    public bool HasDeliveryLeft(long usedBytes, int times = 1) =>
        DeliveryLimitMb is not { } limit || usedBytes < limit * 1024L * 1024L * times;
}

/// <param name="HasValidatedRelease">Its active version is there.</param>
/// <param name="HasVersion">It has a version, active or not yet, which its editors can test.</param>
public sealed record WorkSnapshot(
    Guid Id,
    string WorkspaceId,
    WorkAudience Audience,
    bool IsPublished,
    bool HasValidatedRelease,
    bool IsHidden,
    bool WasPublic = false,
    bool HasVersion = false);

/// <summary>A play grant is bound to the player identity, never to an email or a guessed URL.</summary>
public sealed record PersonPlayGrant(Guid WorkId, string Subject, DateTimeOffset? ExpiresAt = null)
{
    public bool IsActiveAt(DateTimeOffset now) => ExpiresAt is null || ExpiresAt > now;
}

/// <param name="SeesMaker">Whether they may see who publishes the work. What is open to everyone needs that.</param>
public sealed record PlayerContext(
    string? Subject,
    WorkspaceMembership? OwningWorkspaceMembership,
    PersonPlayGrant? PersonGrant,
    bool SeesMaker,
    bool IsOperator = false);
