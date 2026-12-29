namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Idempotency evidence only. Administration keeps the audit trail. The fingerprint binds the request to
/// the operator, action and payload without copying an operator's identity or reason into this database.
/// </summary>
public sealed class FeatureReceipt
{
    public Guid RequestId { get; init; }
    public required string Fingerprint { get; init; }
    public required string Revision { get; init; }
    public DateTimeOffset AppliedAt { get; init; }
}
