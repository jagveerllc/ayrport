using Ayrport.Application.Asks;
using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Drafts, uploads, works whose files are on their way, and the immutable releases made from them.</summary>
internal static class ReleaseModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<WorkUploadRecord>(b =>
        {
            b.ToTable("WorkUploads");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.WorkspaceId).HasMaxLength(64).IsRequired();
            b.Property(x => x.CreatedBySubject).HasMaxLength(256).IsRequired();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.ArchiveSha256).HasMaxLength(64).IsRequired();
            b.Property(x => x.ArchivePath).HasMaxLength(512).IsRequired();
            b.Property(x => x.ErrorCode).HasMaxLength(64);
            b.Property(x => x.ErrorPlace).HasMaxLength(PackagePath.MaxShown);
            b.Property(x => x.ErrorRule).HasMaxLength(32);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.Status, x.CreatedAt });
            b.HasIndex(x => new { x.WorkId, x.CreatedAt });
            // What the person who uploaded them hears about.
            b.HasIndex(x => new { x.CreatedBySubject, x.FinishedAt });
            // The processing worker's sweep for uploads whose bucket objects outlived their result.
            b.HasIndex(x => x.FinishedAt).HasFilter("\"ArtifactsDeletedAt\" IS NULL AND \"FinishedAt\" IS NOT NULL")
                .HasDatabaseName("IX_WorkUploads_ArtifactsPending");
            b.Property(x => x.ReleaseCopiesPending).HasDefaultValue(false);
            b.HasIndex(x => x.Id, "IX_WorkUploads_ReleaseCopiesPending").HasFilter("\"ReleaseCopiesPending\"");
        });
        model.Entity<WorkReleaseRecord>(b =>
        {
            b.ToTable("WorkReleases");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Ignore(x => x.Contents);
            b.Property(x => x.Version).HasMaxLength(64);
            b.Property(x => x.Fingerprint).HasMaxLength(64);
            b.Property(x => x.CoverSha256).HasMaxLength(64);
            b.Property(x => x.Sha256).HasMaxLength(64);
            b.Property(x => x.StorageKey).HasMaxLength(512);
            // A version that was deleted can come back, with the same content (ReleaseCommitter).
            b.HasIndex(x => new { x.WorkId, x.Version }).IsUnique().HasFilter("\"IsValidated\"");
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.WorkId, x.CreatedAt });
            // The retention worker's inactive releases.
            b.HasIndex(x => x.InactiveSince).HasFilter("\"IsValidated\" AND \"InactiveSince\" IS NOT NULL");
        });
        model.Entity<PendingVersionRecord>(b =>
        {
            b.ToTable("PendingVersions");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Subject).HasMaxLength(256).IsRequired();
            b.Property(x => x.State).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.LinkHash).HasMaxLength(64).IsRequired();
            b.Property(x => x.Problem).HasMaxLength(500);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.LinkHash).IsUnique();
            b.HasIndex(x => x.ExpiresAt);
        });
        model.Entity<ReleaseRevisionRecord>(b =>
        {
            b.ToTable("ReleaseRevisions");
            b.HasKey(x => x.WorkId);
            b.Property(x => x.WorkId).ValueGeneratedNever();
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkDraftRecord>(b =>
        {
            b.ToTable("WorkDrafts");
            b.HasKey(x => x.WorkId);
            b.Property(x => x.WorkId).ValueGeneratedNever();
            b.Property(x => x.Content).IsRequired();
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkAskRecord>(b =>
        {
            b.ToTable("WorkAsks");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Subject).HasMaxLength(256).IsRequired();
            b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.State).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.Step).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.Brief).HasMaxLength(StartAskCommandValidator.MaxBrief).IsRequired();
            b.Property(x => x.Model).HasMaxLength(200).IsRequired();
            b.Property(x => x.Code).HasMaxLength(64);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.WorkId, x.CreatedAt });
            b.HasIndex(x => x.Subject);
            // The model works on one at a time.
            b.HasIndex(x => x.WorkId).IsUnique().HasFilter($"\"State\" = '{nameof(AskState.Working)}'").HasDatabaseName("IX_WorkAsks_Working");
        });
        model.Entity<WorkDraftFileRecord>(b =>
        {
            b.ToTable("WorkDraftFiles");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            // Its row goes after its file.
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.WorkId, x.Sha256 });
            b.HasIndex(x => x.ExpiresAt).HasFilter("\"ExpiresAt\" IS NOT NULL");
        });
        model.Entity<ReleaseFileRecord>(b =>
        {
            b.ToTable("ReleaseFiles");
            b.HasKey(x => new { x.ReleaseId, x.Path });
            b.Property(x => x.Path).HasMaxLength(512).IsRequired();
            b.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
            b.HasOne<WorkReleaseRecord>().WithMany().HasForeignKey(x => x.ReleaseId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
