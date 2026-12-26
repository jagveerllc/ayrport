namespace Ayrport.Infrastructure.Database;

/// <summary>
/// When a retention period was first set. A period counts from no earlier than this, so turning a policy on
/// gives everything already in its state a full period's notice. The retention worker adds the row when the period
/// is set and removes it when the period is cleared.
/// </summary>
public sealed class RetentionPolicyRecord
{
    public required string Category { get; set; }
    public DateTimeOffset EnabledAt { get; set; }
}

/// <summary>
/// The retention worker's record of a workspace whose publishing right ended.
/// </summary>
public sealed class WorkspaceRetentionRecord
{
    public required string WorkspaceId { get; set; }

    /// <summary>
    /// When its publishing right was first seen ended (its past paid-through time, when known); null while active.
    /// </summary>
    public DateTimeOffset? PublishingLostAt { get; set; }
}
