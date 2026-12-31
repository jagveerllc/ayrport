using Ayrport.Application.Asks;

namespace Ayrport.Infrastructure.Database;

/// <summary>What somebody asked the AI model for a title (<see cref="Ask"/>). The JSON is as the app writes it.</summary>
public sealed class WorkAskRecord
{
    public Guid Id { get; init; }
    public Guid WorkId { get; init; }
    public required string Subject { get; init; }
    public AskKind Kind { get; init; }
    public AskState State { get; init; }
    public AskStep? Step { get; init; }
    public required string Brief { get; init; }
    public required string Model { get; init; }

    /// <summary>What the model says about it, or why there is nothing.</summary>
    public string? Note { get; init; }
    public string? Code { get; init; }
    public string? Question { get; init; }

    /// <summary>The names of the changed files, with how many lines came and went.</summary>
    public string? Files { get; init; }

    /// <summary>The whole text of these files before and after.</summary>
    public string? Changes { get; init; }
    public string? Test { get; init; }

    /// <summary>How a picture or a voice should be.</summary>
    public string? Picture { get; init; }
    public string? Voice { get; init; }

    /// <summary>The files that came of it, by their hashes.</summary>
    public string? Made { get; init; }
    public long Units { get; init; }
    public AskOutcome? Outcome { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>One that still works then has been interrupted.</summary>
    public DateTimeOffset AliveUntil { get; init; }
}
