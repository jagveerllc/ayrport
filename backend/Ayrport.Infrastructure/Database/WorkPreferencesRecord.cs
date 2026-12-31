namespace Ayrport.Infrastructure.Database;

// Player preferences intentionally do not consume progress slots or split by release/preview.
public sealed class WorkPreferencesRecord
{
    public Guid WorkId { get; set; }
    public required string Subject { get; set; }
    public required string DataJson { get; set; }
    public long Revision { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
