using Ayrport.Application.Works;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// A version of a title that an assistant described, while its files are on their way or being checked
/// (<see cref="PendingVersion"/>). It goes when its release exists, and otherwise after a day.
/// </summary>
public sealed class PendingVersionRecord
{
    public Guid Id { get; set; }
    public Guid WorkId { get; set; }

    /// <summary>Who asked for it. The files are taken in their name.</summary>
    public required string Subject { get; set; }
    public PendingVersionState State { get; set; }

    /// <summary>The <see cref="VersionPlan"/>.</summary>
    public required string PlanJson { get; set; }
    public string? Problem { get; set; }

    /// <summary>SHA-256 of the link that lets its holder send the files, until <see cref="LinkEndsAt"/>.</summary>
    public required string LinkHash { get; set; }
    public DateTimeOffset LinkEndsAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}
