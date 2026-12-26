namespace Ayrport.Infrastructure.Database;

/// <summary>One UTC day of a game's plays (<c>Ayrport.Application.Plays.IPlayRecorder</c>).</summary>
public sealed class GamePlayDayRecord
{
    public Guid GameId { get; set; }
    public DateOnly Day { get; set; }
    public int Plays { get; set; }
    public int SignedInPlays { get; set; }
    public int Players { get; set; }
}

/// <summary>
/// A signed-in player who played a game on a day, by a SHA-256 of their subject: counts each player once per day and
/// over the studio's window. Pruned after <c>PlayStats.PlayerDays</c> days and erased with the player's data.
/// </summary>
public sealed class GameDayPlayerRecord
{
    public Guid GameId { get; set; }
    public DateOnly Day { get; set; }
    public required string SubjectHash { get; set; }
}

/// <summary>A game a signed-in player played: their "Recently played". Erased with the player's data.</summary>
public sealed class PlayerRecentGameRecord
{
    public required string Subject { get; set; }
    public Guid GameId { get; set; }
    public DateTimeOffset LastPlayedAt { get; set; }
    public int Plays { get; set; }
}

/// <summary>
/// One play, by its launch, and what the player page reported about it (<c>ReportPlayCommand</c>). It doesn't say who
/// played. Pruned with the day's players.
/// </summary>
public sealed class GamePlayRecord
{
    public Guid LaunchId { get; set; }
    public Guid GameId { get; set; }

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
public sealed class GameErrorRecord
{
    public Guid GameId { get; set; }
    public Guid ReleaseId { get; set; }
    public DateOnly Day { get; set; }
    public required string Type { get; set; }
    public required string File { get; set; }
    public int Line { get; set; }
    public int Column { get; set; }
    public int Plays { get; set; }
}

/// <summary>A signed-in player's like of a game: one per player and game. Erased with the player's data.</summary>
public sealed class GameLikeRecord
{
    public Guid GameId { get; set; }
    public required string Subject { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
