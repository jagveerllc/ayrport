namespace Ayrport.Infrastructure.Database;

/// <summary>Short-lived access to an editor's exact draft revision. Store only hashes of bearer credentials.</summary>
public sealed class ArtifactTestRecord
{
    public Guid Id { get; set; }
    public Guid GameId { get; set; }
    public required string WorkspaceId { get; set; }
    public required string Subject { get; set; }
    public Guid Revision { get; set; }
    public long ReleaseRevision { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public required string TicketHash { get; set; }
    public string? SessionHash { get; set; }
    public DateTimeOffset? ServedAt { get; set; }
}
