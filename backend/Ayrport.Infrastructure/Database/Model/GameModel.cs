using System.Text.Json;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Ayrport.Infrastructure.Database;

/// <summary>A game, story or other work, its media and its audio.</summary>
internal static class GameModel
{
    public static void Configure(ModelBuilder model, bool relational)
    {
        model.Entity<GameRecord>(b =>
        {
            b.ToTable("Games");
            b.Ignore(x => x.Rating);
            b.Property(x => x.CreatorProduct).HasMaxLength(128);
            b.Property(x => x.CreatorSale).HasDefaultValue(false);
            b.Property(x => x.CreatorTips).HasDefaultValue(false);
            b.Property(x => x.CreatorPrice).HasDefaultValue(0L);
            b.Property(x => x.Suitability).HasMaxLength(16).HasDefaultValue(ContentRating.General);
            b.Property(x => x.ContentNotes).HasMaxLength(ContentRating.MaxNotes).HasDefaultValue("");
            b.Property(x => x.LiveSuitability).HasMaxLength(16).HasDefaultValue(ContentRating.General);
            b.Property(x => x.LiveContentNotes).HasMaxLength(ContentRating.MaxNotes).HasDefaultValue("");
            b.Property(x => x.SupportUrl).HasMaxLength(SupportLink.MaxLength).HasDefaultValue("");
            b.Property(x => x.LiveSupportUrl).HasMaxLength(SupportLink.MaxLength).HasDefaultValue("");
            b.Property(x => x.Color).HasMaxLength(TitleColor.Length).HasDefaultValue("");
            b.Property(x => x.LiveColor).HasMaxLength(TitleColor.Length).HasDefaultValue("");
            b.HasIndex(x => new { x.FirstPublishedAt, x.Id })
                .HasFilter("\"IsPublished\" AND \"Audience\" = 'Public' AND \"RetiredAt\" IS NULL");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.WorkspaceId).HasMaxLength(64).IsRequired();
            b.Property(x => x.Slug).HasMaxLength(120).IsRequired();
            b.Property(x => x.Title).HasMaxLength(200).IsRequired();
            b.Property(x => x.Description).HasMaxLength(2000).IsRequired();
            b.Property(x => x.Audience).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.MetadataRevision).HasDefaultValue(1).IsRequired();
            b.Property(x => x.Labels).HasDefaultValueSql("'{}'::text[]").IsRequired();
            b.Property(x => x.Controls).HasMaxLength(GameDetailsText.MaxControls).HasDefaultValue("").IsRequired();
            b.Property(x => x.InputDevices).HasDefaultValueSql("'{}'::text[]").IsRequired();
            b.Property(x => x.Tags).HasDefaultValueSql("'{}'::text[]").IsRequired();
            b.Property(x => x.DisplayMode).HasMaxLength(16).HasDefaultValue(GameDisplayModes.Wide).IsRequired();
            b.Property(x => x.LiveMetadataRevision).HasDefaultValue(1).IsRequired();
            b.Property(x => x.LiveTitle).HasMaxLength(200).HasDefaultValue("").IsRequired();
            b.Property(x => x.LiveDescription).HasMaxLength(2000).HasDefaultValue("").IsRequired();
            b.Property(x => x.LiveLabels).HasDefaultValueSql("'{}'::text[]").IsRequired();
            b.Property(x => x.LiveControls).HasMaxLength(GameDetailsText.MaxControls).HasDefaultValue("")
                .IsRequired();
            b.Property(x => x.LiveInputDevices).HasDefaultValueSql("'{}'::text[]").IsRequired();
            b.Property(x => x.LiveTags).HasDefaultValueSql("'{}'::text[]").IsRequired();
            b.Property(x => x.LiveNames).HasDefaultValue("").IsRequired();
            b.Property<uint>("xmin").IsRowVersion();
            b.HasIndex(x => x.Slug).IsUnique();
            b.HasIndex(x => new { x.WorkspaceId, x.UpdatedAt });
            b.HasIndex(x => new { x.Audience, x.IsPublished });
            // The public catalog's order over its candidates (GameRepository.ListCatalogCandidatesAsync).
            b.HasIndex(x => new { x.UpdatedAt, x.Id }).IsDescending(true, true)
                .HasFilter("\"IsPublished\" AND \"Audience\" = 'Public' AND \"RetiredAt\" IS NULL")
                .HasDatabaseName("IX_Games_PublicCatalog");
        });
        model.Entity<GameMediaRecord>(b =>
        {
            b.ToTable("GameMedia", table => table.HasCheckConstraint("CK_GameMedia_Owner",
                "(\"GameId\" IS NULL) <> (\"CollectionId\" IS NULL)"));
            b.HasIndex(x => x.PendingWorkId).HasFilter("\"PendingWorkId\" IS NOT NULL AND \"DeletedAt\" IS NULL");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.SourceFormat).HasConversion<string>().HasMaxLength(8).IsRequired();
            b.Property(x => x.AltText).HasMaxLength(GameMediaLimits.MaxAltText).IsRequired();
            b.Property(x => x.Caption).HasMaxLength(GameMediaLimits.MaxCaption);
            b.Property(x => x.LiveKind).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.LiveAltText).HasMaxLength(GameMediaLimits.MaxAltText).HasDefaultValue("").IsRequired();
            b.Property(x => x.LiveCaption).HasMaxLength(GameMediaLimits.MaxCaption);
            b.Property(x => x.ErrorCode).HasMaxLength(64);
            b.Property(x => x.SourceSha256).HasMaxLength(64).IsRequired();
            b.Property(x => x.CreatedBySubject).HasMaxLength(256).IsRequired();
            // A change racing the worker's commit (or another editor) fails instead of altering visible media
            // without a revision bump.
            b.Property<uint>("xmin").IsRowVersion();
            // Stored files outlive rows only through the cleanup worker, so a game can't silently drop them.
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.GameId, x.Kind, x.Position });
            b.HasIndex(x => x.CollectionId).HasFilter("\"CollectionId\" IS NOT NULL AND \"DeletedAt\" IS NULL");
            // What players see of a game (GameMediaRepository.ListLiveAsync).
            b.HasIndex(x => x.GameId).HasFilter("\"IsLive\"").HasDatabaseName("IX_GameMedia_Live");
            b.HasIndex(x => new { x.Status, x.CreatedAt });
            b.HasIndex(x => x.DeletedAt).HasFilter("\"DeletedAt\" IS NOT NULL");
        });
        model.Entity<GameMediaRenditionRecord>(b =>
        {
            b.ToTable("GameMediaRenditions");
            b.HasKey(x => new { x.MediaId, x.Name });
            b.Property(x => x.Name).HasMaxLength(16).IsRequired();
            b.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            b.HasOne<GameMediaRecord>().WithMany().HasForeignKey(x => x.MediaId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
