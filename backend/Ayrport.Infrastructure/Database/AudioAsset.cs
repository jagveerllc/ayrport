namespace Ayrport.Infrastructure.Database;

/// <summary>A table of earlier versions, which nothing reads or writes.</summary>
public sealed class AudioAsset
{
    public Guid Id { get; set; }
    public Guid GameId { get; set; }
    public string Status { get; set; } = "Pending";

    public string? ErrorCode { get; set; }
    public string Format { get; set; } = "";
    public Guid? ClipAudioId { get; set; }
    public Guid? SourceAudioId { get; set; }
    public int? ClipStartSeconds { get; set; }
    public int? ClipDurationSeconds { get; set; }
    public long ClipBytes { get; set; }
    public long Bytes { get; set; }
    public int DurationSeconds { get; set; }
    public int[] Waveform { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? CleanedAt { get; set; }
}
