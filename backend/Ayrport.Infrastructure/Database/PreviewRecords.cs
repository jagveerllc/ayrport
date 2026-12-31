using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// A preview that a title has or had. What it is stands in the version's file: this keeps who saw and won it, whether its maker
/// turned it off, and what Explore draws its cards by.
/// </summary>
public sealed class PreviewRecord
{
    public Guid Id { get; init; }
    public Guid WorkId { get; init; }

    /// <summary>Its ID in the file. A title has one preview by a name, whichever version it is in.</summary>
    public required string Name { get; init; }

    /// <summary>The active version that last had it. Another one than the title has now: it is gone.</summary>
    public Guid ReleaseId { get; set; }
    public required string Mode { get; set; }

    /// <summary>It says which files it loads, as a title for sale needs.</summary>
    public bool NamesFiles { get; set; }
    public DateTimeOffset? HiddenAt { get; set; }
}

/// <summary>Somebody won a challenge.</summary>
public sealed class PreviewCompletionRecord
{
    public Guid WorkId { get; init; }
    public Guid PreviewId { get; init; }
    public required string Subject { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}

/// <summary>A card of Explore that a person has seen, kept for <c>ISeenCards.KeptDays</c> days.</summary>
public sealed class SeenCardRecord
{
    public required string Subject { get; init; }

    /// <summary>The preview.</summary>
    public Guid CardId { get; init; }
    public Guid WorkId { get; init; }
    public DateTimeOffset SeenAt { get; init; }
}

internal static class PreviewModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<PreviewRecord>(b =>
        {
            b.ToTable("Previews");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Name).HasMaxLength(64);
            b.Property(x => x.Mode).HasMaxLength(16);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.WorkId, x.Name }).IsUnique();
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
