namespace Ayrport.Infrastructure.Database;

/// <summary>
/// A game's scoreboard and its settings (<c>Ayrport.Application.GameServices.BoardSettings</c>), shared by the
/// published game and its preview. Made by the studio, or by a game's first score on it with the default settings.
/// </summary>
public sealed class GameBoardRecord
{
    public Guid GameId { get; set; }
    public required string Board { get; set; }

    /// <summary>The title players read; null shows the key made readable.</summary>
    public string? Title { get; set; }

    /// <summary><c>descending</c> (higher wins) or <c>ascending</c> (lower wins).</summary>
    public required string Order { get; set; }

    /// <summary><c>integer</c>, <c>time</c> (milliseconds) or <c>decimal</c>.</summary>
    public required string Format { get; set; }

    public int Decimals { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class GameScoreRecord
{
    public Guid GameId { get; set; }
    public bool Preview { get; set; }
    public required string Board { get; set; }
    public required string Subject { get; set; }
    public required string PlayerId { get; set; }
    public long Score { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class GameRoomRecord
{
    public Guid Id { get; set; }
    public Guid GameId { get; set; }
    public bool Preview { get; set; }

    /// <summary>The subject of the player who created it; empty once they deleted their data.</summary>
    public required string Creator { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The last message's sequence number (0 before the first).</summary>
    public long Sequence { get; set; }
}

/// <summary>
/// A player who joined a room and didn't leave it: present while <see cref="SeenAt"/> is within
/// <c>Ayrport.Application.GameServices.GameRooms.Presence</c>, and let back in after that while there is space.
/// </summary>
public sealed class GameRoomPlayerRecord
{
    public Guid RoomId { get; set; }
    public required string Subject { get; set; }
    public DateTimeOffset SeenAt { get; set; }
}

/// <summary>One of a room's retained messages (the last <c>GameRooms.RetainedMessages</c>).</summary>
public sealed class GameRoomMessageRecord
{
    public Guid RoomId { get; set; }
    public long Sequence { get; set; }

    /// <summary>The sender's pseudonym in the room's game.</summary>
    public required string PlayerId { get; set; }

    public required string RequestId { get; set; }
    public required string DataJson { get; set; }
}

public sealed class GameSocketTicketRecord
{
    public required string Hash { get; set; }
    public Guid GameId { get; set; }
    public Guid RoomId { get; set; }
    public required string Subject { get; set; }
    public bool Preview { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>
/// A player's unlock of one of a game's achievements, by a SHA-256 of their subject (as a game's day players, so the
/// game page's rates count unlocks among its recent players). Erased with the player's data.
/// </summary>
public sealed class GameAchievementUnlockRecord
{
    public Guid GameId { get; set; }
    public bool Preview { get; set; }
    public required string SubjectHash { get; set; }
    public required string Achievement { get; set; }
    public DateTimeOffset UnlockedAt { get; set; }
}
