using Ayrport.Application.Previews;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>A one-use ticket, then one release's files on an isolated host. Neither secret is kept.</summary>
public sealed class PreviewLaunchRecord
{
    public Guid Id { get; init; }
    public Guid WorkId { get; init; }
    public Guid PreviewId { get; init; }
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

    /// <summary>The content notice that was confirmed before it started. Null for a title without one.</summary>
    public string? ApprovedNotice { get; init; }
}

/// <summary>Full-work progress, keyed by stable challenge rather than by release or attempt.</summary>
public sealed class PreviewCompletionRecord
{
    public Guid WorkId { get; init; }
    public Guid PreviewId { get; init; }
    public required string Subject { get; init; }
    public Guid RevisionId { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}

/// <summary>A card of Explore that a person has seen, kept for <see cref="ISeenCards.KeptDays"/> days.</summary>
public sealed class SeenCardRecord
{
    public required string Subject { get; init; }

    /// <summary>The preview.</summary>
    public Guid CardId { get; init; }
    public Guid WorkId { get; init; }
    public DateTimeOffset SeenAt { get; init; }
}

public static class PreviewLaunchModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<PreviewLaunchRecord>(b =>
        {
            b.ToTable("PreviewLaunches");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.TicketHash).HasMaxLength(64);
            b.Property(x => x.SessionHash).HasMaxLength(64);
            b.Property(x => x.ApprovedNotice).HasMaxLength(64);
            b.HasOne<PreviewRevisionRecord>().WithMany().HasForeignKey(x => x.RevisionId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.ExpiresAt);
            b.HasIndex(x => x.Subject);
        });
        model.Entity<PreviewCompletionRecord>(b =>
        {
            b.ToTable("PreviewCompletions");
            b.HasKey(x => new { x.Subject, x.PreviewId });
            b.Property(x => x.Subject).HasMaxLength(256);
            b.HasOne<PreviewRecord>().WithMany().HasForeignKey(x => x.PreviewId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.WorkId, x.Subject });
        });
        model.Entity<SeenCardRecord>(b =>
        {
            b.ToTable("SeenCards");
            b.HasKey(x => new { x.Subject, x.CardId });
            b.Property(x => x.Subject).HasMaxLength(256);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.SeenAt);
        });
    }
}
