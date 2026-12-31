using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Who may play a work, and who a moderator hid.</summary>
internal static class AccessModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<WorkPlayGrantRecord>(b =>
        {
            b.ToTable("WorkPlayGrants");
            b.HasKey(x => new { x.WorkId, x.Subject });
            // Existing grants get an id when the column is added.
            b.Property(x => x.Id).HasDefaultValueSql("gen_random_uuid()");
            b.HasIndex(x => x.Id).IsUnique();
            b.HasIndex(x => x.Subject);
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.Email).HasMaxLength(254);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkShareInvitationRecord>(b =>
        {
            b.ToTable("WorkShareInvitations");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Email).HasMaxLength(254).IsRequired();
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            b.Property(x => x.InvitedBySubject).HasMaxLength(256).IsRequired();
            b.Property(x => x.InvitedByName).HasMaxLength(200);
            b.Property(x => x.RespondedBySubject).HasMaxLength(256);
            b.HasIndex(x => x.TokenHash).IsUnique();
            b.HasIndex(x => new { x.WorkId, x.Status });
            // One pending invitation per address and work; the recipient's list reads these.
            b.HasIndex(x => new { x.Email, x.WorkId }).IsUnique().HasFilter("\"Status\" = 'Pending'");
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
