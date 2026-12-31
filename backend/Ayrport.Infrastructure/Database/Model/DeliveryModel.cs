using Jagveer.Platform.Runtime.Downloads;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Launches, what they send, and how much a work is played.</summary>
internal static class DeliveryModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ArtifactTestRecord>(b =>
        {
            b.ToTable("ArtifactTests");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.WorkspaceId).HasMaxLength(64).IsRequired();
            b.Property(x => x.Subject).HasMaxLength(256).IsRequired();
            b.Property(x => x.TicketHash).HasMaxLength(64).IsRequired();
            b.Property(x => x.SessionHash).HasMaxLength(64);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.ExpiresAt);
        });
        model.Entity<WorkLaunchRecord>(b =>
        {
            b.ToTable("WorkLaunches");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.TicketHash).HasMaxLength(64).IsRequired();
            b.Property(x => x.SessionHash).HasMaxLength(64);
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.Preview).HasMaxLength(64);
            b.Property(x => x.ApprovedNotice).HasMaxLength(64);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.TicketHash).IsUnique();
            b.HasIndex(x => x.SessionHash).IsUnique();
            b.HasIndex(x => x.SessionExpiresAt);
            b.HasIndex(x => x.Subject);
        });
        model.Entity<WorkDownloadRecord>(b =>
        {
            b.ToTable("WorkDownloads");
            b.HasKey(x => x.TokenHash);
            b.Property(x => x.TokenHash).HasMaxLength(64);
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.ApprovedNotice).HasMaxLength(64);
            b.HasOne<WorkReleaseRecord>().WithMany().HasForeignKey(x => x.ReleaseId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.ExpiresAt);
            b.HasIndex(x => x.Subject);
        });
        model.AddDownloadTable();
        model.Entity<WorkPlayDayRecord>(b =>
        {
            b.HasKey(x => new { x.WorkId, x.Day });
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkDayPlayerRecord>(b =>
        {
            b.HasKey(x => new { x.WorkId, x.Day, x.SubjectHash });
            b.Property(x => x.SubjectHash).HasMaxLength(64);
            b.HasIndex(x => x.Day);
            b.HasIndex(x => x.SubjectHash);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkPlayRecord>(b =>
        {
            b.HasKey(x => x.LaunchId);
            b.Property(x => x.LaunchId).ValueGeneratedNever();
            b.Property(x => x.Source).HasMaxLength(100);
            b.Property(x => x.Device).HasMaxLength(16);
            b.HasIndex(x => new { x.WorkId, x.Day });
            b.HasIndex(x => x.Day);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkErrorRecord>(b =>
        {
            b.HasKey(x => new { x.WorkId, x.Day, x.ReleaseId, x.File, x.Line, x.Column, x.Type });
            b.Property(x => x.Type).HasMaxLength(32);
            b.Property(x => x.File).HasMaxLength(240);
            b.HasIndex(x => x.Day);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<PlayerRecentWorkRecord>(b =>
        {
            b.HasKey(x => new { x.Subject, x.WorkId });
            b.Property(x => x.Subject).HasMaxLength(256);
            b.HasIndex(x => new { x.Subject, x.LastPlayedAt });
            b.HasIndex(x => x.LastPlayedAt);
            b.HasIndex(x => x.WorkId);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
