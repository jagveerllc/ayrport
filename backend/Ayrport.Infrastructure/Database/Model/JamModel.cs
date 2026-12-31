using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Work jams, their entries and the votes for them.</summary>
internal static class JamModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<JamRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Title).HasMaxLength(80);
            b.Property(x => x.Theme).HasMaxLength(160);
            b.Property(x => x.Description).HasMaxLength(2000);
        });
        model.Entity<JamEntryRecord>(b =>
        {
            b.HasKey(x => new { x.JamId, x.WorkId });
            b.Property(x => x.WorkspaceId).HasMaxLength(64);
            // A workspace has one entry in a jam.
            b.HasIndex(x => new { x.JamId, x.WorkspaceId }).IsUnique();
            b.HasOne<JamRecord>().WithMany().HasForeignKey(x => x.JamId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<JamVoteRecord>(b =>
        {
            b.HasKey(x => new { x.JamId, x.WorkId, x.Subject });
            b.Property(x => x.Subject).HasMaxLength(256);
            b.HasIndex(x => x.Subject);
            b.HasOne<JamEntryRecord>().WithMany().HasForeignKey(x => new { x.JamId, x.WorkId }).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
