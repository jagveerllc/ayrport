using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Immutable metadata from the verified release manifest, for gamelets or story excerpts.</summary>
public sealed class ReleaseGameletRecord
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
    public string? Suitability { get; init; }
    public string? ContentNotes { get; init; }

    public GameletDeclaration Declaration() => new(Slug, Title, Objective, DurationSeconds, AchievementId,
        RouteId, Suitability, ContentNotes, Mode);

    public static ReleaseGameletRecord From(Guid releaseId, GameletDeclaration d, int position,
        ProcessedPackage? verified = null) => new()
    {
        ReleaseId = releaseId, Slug = d.Slug, Title = d.Title, Objective = d.Objective, Position = position,
        DurationSeconds = d.DurationSeconds, AchievementId = d.AchievementId, Mode = d.Mode,
        Sha256 = d.Mode is null ? d.Digest() :
            d.PreviewDigest(releaseId, verified ?? throw new ArgumentNullException(nameof(verified))),
        RouteId = d.RouteId, Suitability = d.Suitability, ContentNotes = d.ContentNotes
    };
}

/// <summary>One slot on a publication. A revision under review has no effect on a live slot.</summary>
public sealed class GameletRecord
{
    public Guid Id { get; init; }
    public Guid GameId { get; init; }
    public required string Slug { get; init; }
    public int Slot { get; init; }
    public Guid? ActiveRevisionId { get; set; }
    public Guid StateToken { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? RetiredAt { get; set; }
}

public sealed class GameletRevisionRecord
{
    public Guid Id { get; init; }
    public Guid GameletId { get; init; }
    /// <summary>
    /// Reviewed release for artifact previews and excerpts. Only legacy gamelets may omit it.
    /// </summary>
    public Guid? ReleaseId { get; init; }
    public required string Title { get; init; }
    public required string Objective { get; init; }
    public int DurationSeconds { get; init; }
    public string? AchievementId { get; init; }
    public required string Sha256 { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
}

internal static class GameletModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ReleaseGameletRecord>(b =>
        {
            b.ToTable("ReleaseGamelets");
            b.HasKey(d => new { d.ReleaseId, d.Slug });
            b.Property(d => d.Slug).HasMaxLength(64);
            b.Property(d => d.Title).HasMaxLength(640);
            b.Property(d => d.Objective).HasMaxLength(1600);
            b.Property(d => d.Sha256).HasMaxLength(64);
            b.Property(d => d.AchievementId).HasMaxLength(32);
            b.Property(d => d.Mode).HasMaxLength(16);
            b.Property(d => d.RouteId).HasMaxLength(64);
            b.Property(d => d.Suitability).HasMaxLength(16);
            b.Property(d => d.ContentNotes).HasMaxLength(4000);
            b.HasOne<GameReleaseRecord>().WithMany().HasForeignKey(d => d.ReleaseId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<GameletRecord>(b =>
        {
            b.ToTable("Gamelets", t => t.HasCheckConstraint("CK_Gamelets_Slot", "\"Slot\" BETWEEN 1 AND 20"));
            b.HasKey(g => g.Id);
            b.Property(g => g.Id).ValueGeneratedNever();
            b.Property(g => g.StateToken).IsConcurrencyToken();
            b.Property(g => g.Slug).HasMaxLength(64);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(g => g.GameId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(g => new { g.GameId, g.Slug }).IsUnique();
            b.HasIndex(g => new { g.GameId, g.Slot }).IsUnique().HasFilter("\"RetiredAt\" IS NULL");
            b.HasOne<GameletRevisionRecord>().WithMany()
                .HasForeignKey(g => new { GameletId = g.Id, Id = g.ActiveRevisionId })
                .HasPrincipalKey(r => new { r.GameletId, r.Id }).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<GameletRevisionRecord>(b =>
        {
            b.ToTable("GameletRevisions");
            b.HasKey(r => r.Id);
            b.Property(r => r.Id).ValueGeneratedNever();
            b.Property(r => r.Title).HasMaxLength(640);
            b.Property(r => r.Objective).HasMaxLength(1600);
            b.Property(r => r.Sha256).HasMaxLength(64);
            b.Property(r => r.AchievementId).HasMaxLength(32);
            b.HasIndex(r => new { r.GameletId, r.CreatedAt });
            b.HasOne<GameletRecord>().WithMany().HasForeignKey(r => r.GameletId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
