using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>A one-use ticket, then one release's files on an isolated host. Neither secret is kept.</summary>
public sealed class GameletLaunchRecord
{
    public Guid Id { get; init; }
    public Guid GameId { get; init; }
    public Guid GameletId { get; init; }
    public Guid RevisionId { get; init; }
    public Guid ReleaseId { get; init; }
    public string? Subject { get; init; }
    public bool Preview { get; init; }
    public DateTimeOffset IssuedAt { get; init; }
    public required string TicketHash { get; init; }
    public string? SessionHash { get; set; }
    public DateTimeOffset? RedeemedAt { get; set; }
    public DateTimeOffset? ServedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>Full-game progress, keyed by stable challenge rather than by release or attempt.</summary>
public sealed class GameletCompletionRecord
{
    public Guid GameId { get; init; }
    public Guid GameletId { get; init; }
    public required string Subject { get; init; }
    public Guid RevisionId { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}

public static class GameletLaunchModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<GameletLaunchRecord>(b =>
        {
            b.ToTable("GameletLaunches");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.TicketHash).HasMaxLength(64);
            b.Property(x => x.SessionHash).HasMaxLength(64);
            b.HasOne<GameletRevisionRecord>().WithMany().HasForeignKey(x => x.RevisionId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.ExpiresAt);
            b.HasIndex(x => x.Subject);
        });
        model.Entity<GameletCompletionRecord>(b =>
        {
            b.ToTable("GameletCompletions");
            b.HasKey(x => new { x.Subject, x.GameletId });
            b.Property(x => x.Subject).HasMaxLength(256);
            b.HasOne<GameletRecord>().WithMany().HasForeignKey(x => x.GameletId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.GameId, x.Subject });
        });
    }
}
