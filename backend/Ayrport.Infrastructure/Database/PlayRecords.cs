namespace Ayrport.Infrastructure.Database;

/// <summary>One UTC day of a work's plays (<c>Ayrport.Application.Plays.IPlayRecorder</c>).</summary>
public sealed class WorkPlayDayRecord
{
    public Guid WorkId { get; set; }
    public DateOnly Day { get; set; }
    public int Plays { get; set; }
    public int SignedInPlays { get; set; }
    public int Players { get; set; }
}

/// <summary>
/// A signed-in player who played a work on a day, by a SHA-256 of their subject: counts each player once per day and
/// over the studio's window. Pruned after <c>PlayStats.PlayerDays</c> days and erased with the player's data.
/// </summary>
public sealed class WorkDayPlayerRecord
{
    public Guid WorkId { get; set; }
    public DateOnly Day { get; set; }
    public required string SubjectHash { get; set; }
}

/// <summary>A work a signed-in player played: their "Recently played". Erased with the player's data.</summary>
public sealed class PlayerRecentWorkRecord
{
    public required string Subject { get; set; }
    public Guid WorkId { get; set; }
    public DateTimeOffset LastPlayedAt { get; set; }
    public int Plays { get; set; }
}

/// <summary>
/// One play, by its launch, and what the player page reported about it (<c>ReportPlayCommand</c>). It doesn't say who
/// played. Pruned with the day's players.
/// </summary>
public sealed class WorkPlayRecord
{
    public Guid LaunchId { get; set; }
    public Guid WorkId { get; set; }

    /// <summary>The build. It may be deleted since.</summary>
    public Guid ReleaseId { get; set; }
    public DateOnly Day { get; set; }
    public string? Source { get; set; }
    public string? Device { get; set; }
    public int? LoadMilliseconds { get; set; }
    public int? Seconds { get; set; }

    /// <summary>How many different script errors it reported.</summary>
    public int Errors { get; set; }
}

/// <summary>In how many plays of a UTC day a build's script failed at a place. Pruned with the plays.</summary>
public sealed class WorkErrorRecord
{
    public Guid WorkId { get; set; }
    public Guid ReleaseId { get; set; }
    public DateOnly Day { get; set; }
    public required string Type { get; set; }
    public required string File { get; set; }
    public int Line { get; set; }
    public int Column { get; set; }
    public int Plays { get; set; }
}

/// <summary>A signed-in player's like of a work: one per player and work. Erased with the player's data.</summary>
public sealed class WorkLikeRecord
{
    public Guid WorkId { get; set; }
    public required string Subject { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
