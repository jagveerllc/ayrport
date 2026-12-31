using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Drafts, uploads, works whose files are on their way, and the immutable releases made from them.</summary>
internal static class ReleaseModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<GameUploadRecord>(b =>
        {
            b.ToTable("GameUploads");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.WorkspaceId).HasMaxLength(64).IsRequired();
            b.Property(x => x.CreatedBySubject).HasMaxLength(256).IsRequired();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.ArchiveSha256).HasMaxLength(64).IsRequired();
            b.Property(x => x.ArchivePath).HasMaxLength(512).IsRequired();
            b.Property(x => x.ErrorCode).HasMaxLength(64);
            b.Property(x => x.ErrorFile).HasMaxLength(PackagePath.MaxShown);
            b.Property(x => x.Version).HasMaxLength(ReleaseDetails.MaxVersion);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.Status, x.CreatedAt });
            b.HasIndex(x => new { x.GameId, x.CreatedAt });
            // What the person who uploaded them hears about.
            b.HasIndex(x => new { x.CreatedBySubject, x.FinishedAt });
            // The processing worker's sweep for uploads whose bucket objects outlived their result.
            b.HasIndex(x => x.FinishedAt).HasFilter("\"ArtifactsDeletedAt\" IS NULL AND \"FinishedAt\" IS NOT NULL")
                .HasDatabaseName("IX_GameUploads_ArtifactsPending");
            b.Property(x => x.ReleaseCopiesPending).HasDefaultValue(false);
            b.HasIndex(x => x.Id, "IX_GameUploads_ReleaseCopiesPending").HasFilter("\"ReleaseCopiesPending\"");
        });
        model.Entity<GameReleaseRecord>(b =>
        {
            b.Property(x => x.NativeBytes).HasDefaultValue(0L);
            b.Property(x => x.StoryManifestJson).HasColumnType("jsonb");
            b.Property(x => x.ArtifactJson).HasColumnType("jsonb");
            // Catalog lookups join on ActiveReleaseId and test containment of a category in the verified document.
            b.HasIndex(x => x.ArtifactJson).HasMethod("gin").HasOperators("jsonb_path_ops")
                .HasFilter("\"ArtifactJson\" IS NOT NULL");
            b.ToTable("GameReleases", table => table.HasCheckConstraint("CK_GameReleases_OneDeclaration",
                "\"ArtifactJson\" IS NULL OR (\"NativeJson\" IS NULL AND \"StoryManifestJson\" IS NULL AND jsonb_typeof(\"ArtifactJson\") = 'object')"));
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            b.Property(x => x.StorageKey).HasMaxLength(512).IsRequired();
            b.Property(x => x.Version).HasMaxLength(ReleaseDetails.MaxVersion);
            b.Property(x => x.Notes).HasMaxLength(ReleaseDetails.MaxNotes);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.GameId, x.CreatedAt });
            // The retention worker's inactive releases.
            b.HasIndex(x => x.InactiveSince).HasFilter("\"IsValidated\" AND \"InactiveSince\" IS NOT NULL");
        });
        model.Entity<PendingWorkRecord>(b =>
        {
            b.ToTable("PendingWorks");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Subject).HasMaxLength(256).IsRequired();
            b.Property(x => x.State).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.LinkHash).HasMaxLength(64).IsRequired();
            b.Property(x => x.Problem).HasMaxLength(500);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.LinkHash).IsUnique();
            // Of earlier versions. No work has this state any more.
            b.HasIndex(x => new { x.CreatedAt, x.Id }).HasFilter("\"State\" = 'Checking'");
            b.HasIndex(x => x.ExpiresAt);
        });
        model.Entity<ReleaseRevisionRecord>(b =>
        {
            b.ToTable("ReleaseRevisions");
            b.HasKey(x => x.GameId);
            b.Property(x => x.GameId).ValueGeneratedNever();
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkDraftRecord>(b =>
        {
            b.ToTable("WorkDrafts");
            b.HasKey(x => x.GameId);
            b.Property(x => x.GameId).ValueGeneratedNever();
            b.Property(x => x.Content).IsRequired();
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<ProjectSourceRecord>(b =>
        {
            b.ToTable("ProjectSources");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.InputSha256).HasMaxLength(64);
            b.Property(x => x.OutputSha256).HasMaxLength(64);
            b.Property(x => x.Compiler).HasMaxLength(64);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<GameReleaseRecord>().WithMany().HasForeignKey(x => x.ReleaseId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.ReleaseId).IsUnique();
            b.HasIndex(x => new { x.GameId, x.Revision, x.ReleaseRevision }).IsUnique();
            b.HasIndex(x => x.ExpiresAt).HasFilter("\"ExpiresAt\" IS NOT NULL");
        });
        model.Entity<ProjectSourceFileRecord>(b =>
        {
            b.ToTable("ProjectSourceFiles");
            b.HasKey(x => new { x.SourceId, x.FileId });
            b.HasOne<ProjectSourceRecord>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<WorkDraftFileRecord>().WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<WorkDraftFileRecord>(b =>
        {
            b.ToTable("WorkDraftFiles");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            // Its row goes after its file.
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.GameId, x.Sha256 });
            b.HasIndex(x => x.ExpiresAt).HasFilter("\"ExpiresAt\" IS NOT NULL");
        });
        model.Entity<ReleaseFileRecord>(b =>
        {
            b.ToTable("ReleaseFiles");
            b.HasKey(x => new { x.ReleaseId, x.Path });
            b.Property(x => x.Path).HasMaxLength(512).IsRequired();
            b.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            b.HasOne<GameReleaseRecord>().WithMany().HasForeignKey(x => x.ReleaseId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
