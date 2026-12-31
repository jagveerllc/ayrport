using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Immutable metadata from the verified release manifest, for its previews.</summary>
public sealed class ReleasePreviewRecord
{
    public Guid ReleaseId { get; init; }
    public required string Slug { get; init; }
    public required string Title { get; init; }
    public required string Objective { get; init; }
    public required string Sha256 { get; init; }
    public int Position { get; init; }
    public int DurationSeconds { get; init; }
    public string? AchievementId { get; init; }
    public string? Mode { get; init; }
    public string? RouteId { get; init; }

    public PreviewDeclaration Declaration() => new(Slug, Title, Objective, DurationSeconds, AchievementId,
        RouteId, Mode);

    public static ReleasePreviewRecord From(Guid releaseId, PreviewDeclaration d, int position,
        ProcessedPackage verified) => new()
    {
        ReleaseId = releaseId, Slug = d.Slug, Title = d.Title, Objective = d.Objective, Position = position,
        DurationSeconds = d.DurationSeconds, AchievementId = d.AchievementId, Mode = d.Mode,
        Sha256 = d.PreviewDigest(releaseId, verified), RouteId = d.RouteId
    };
}

/// <summary>One slot on a publication. A revision under review has no effect on a live slot.</summary>
public sealed class PreviewRecord
{
    public Guid Id { get; init; }
    public Guid WorkId { get; init; }
    public required string Slug { get; init; }
    public int Slot { get; init; }
    public Guid? ActiveRevisionId { get; set; }
    public Guid StateToken { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? RetiredAt { get; set; }
}

public sealed class PreviewRevisionRecord
{
    public Guid Id { get; init; }
    public Guid PreviewId { get; init; }
    /// <summary>The release that has the reviewed preview.</summary>
    public Guid? ReleaseId { get; init; }
    public required string Title { get; init; }
    public required string Objective { get; init; }
    public int DurationSeconds { get; init; }
    public string? AchievementId { get; init; }
    public required string Sha256 { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

internal static class PreviewModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ReleasePreviewRecord>(b =>
        {
            b.ToTable("ReleasePreviews");
            b.HasKey(d => new { d.ReleaseId, d.Slug });
            b.Property(d => d.Slug).HasMaxLength(64);
            b.Property(d => d.Title).HasMaxLength(640);
            b.Property(d => d.Objective).HasMaxLength(1600);
            b.Property(d => d.Sha256).HasMaxLength(64);
            b.Property(d => d.AchievementId).HasMaxLength(32);
            b.Property(d => d.Mode).HasMaxLength(16);
            b.Property(d => d.RouteId).HasMaxLength(64);
            b.HasOne<WorkReleaseRecord>().WithMany().HasForeignKey(d => d.ReleaseId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<PreviewRecord>(b =>
        {
            b.ToTable("Previews", t => t.HasCheckConstraint("CK_Previews_Slot", "\"Slot\" BETWEEN 1 AND 20"));
            b.HasKey(g => g.Id);
            b.Property(g => g.Id).ValueGeneratedNever();
            b.Property(g => g.StateToken).IsConcurrencyToken();
            b.Property(g => g.Slug).HasMaxLength(64);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(g => g.WorkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(g => new { g.WorkId, g.Slug }).IsUnique();
            b.HasIndex(g => new { g.WorkId, g.Slot }).IsUnique().HasFilter("\"RetiredAt\" IS NULL");
            b.HasOne<PreviewRevisionRecord>().WithMany()
                .HasForeignKey(g => new { PreviewId = g.Id, Id = g.ActiveRevisionId })
                .HasPrincipalKey(r => new { r.PreviewId, r.Id }).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<PreviewRevisionRecord>(b =>
        {
            b.ToTable("PreviewRevisions");
            b.HasKey(r => r.Id);
            b.Property(r => r.Id).ValueGeneratedNever();
            b.Property(r => r.Title).HasMaxLength(640);
            b.Property(r => r.Objective).HasMaxLength(1600);
            b.Property(r => r.Sha256).HasMaxLength(64);
            b.Property(r => r.AchievementId).HasMaxLength(32);
            b.HasIndex(r => new { r.PreviewId, r.CreatedAt });
            b.HasOne<PreviewRecord>().WithMany().HasForeignKey(r => r.PreviewId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
