using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Scores, achievements, rooms and live connections.</summary>
internal static class WorkServicesModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<WorkScoreRecord>(b =>
        {
            b.HasKey(x => new { x.WorkId, x.Test, x.Board, x.Subject });
            b.Property(x => x.Board).HasMaxLength(64);
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.PlayerId).HasMaxLength(32);
            b.HasIndex(x => new { x.WorkId, x.Test, x.Board, x.Score });
            // Someone's scores in every work: whether they have a page here, and erasing their data.
            b.HasIndex(x => x.Subject);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkAchievementUnlockRecord>(b =>
        {
            b.HasKey(x => new { x.WorkId, x.Test, x.SubjectHash, x.Achievement });
            b.Property(x => x.SubjectHash).HasMaxLength(64);
            b.Property(x => x.Achievement).HasMaxLength(64);
            // Erasing a player's data finds their unlocks by hash.
            b.HasIndex(x => x.SubjectHash);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkRoomRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Creator).HasMaxLength(256);
            b.HasIndex(x => new { x.WorkId, x.Test, x.ExpiresAt });
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkRoomPlayerRecord>(b =>
        {
            b.HasKey(x => new { x.RoomId, x.Subject });
            b.Property(x => x.Subject).HasMaxLength(256);
            // A player's rooms, for erasing their data.
            b.HasIndex(x => x.Subject);
            b.HasOne<WorkRoomRecord>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkRoomMessageRecord>(b =>
        {
            b.HasKey(x => new { x.RoomId, x.Sequence });
            b.Property(x => x.PlayerId).HasMaxLength(32);
            b.Property(x => x.RequestId).HasMaxLength(64);
            b.Property(x => x.DataJson).HasColumnType("json");
            // A retried message is found by its sender and request id (and a player's messages, for erasing them).
            b.HasIndex(x => new { x.RoomId, x.PlayerId, x.RequestId }).IsUnique();
            b.HasIndex(x => x.PlayerId);
            b.HasOne<WorkRoomRecord>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkSocketTicketRecord>(b =>
        {
            b.HasKey(x => x.Hash);
            b.Property(x => x.Hash).HasMaxLength(64);
            b.Property(x => x.Subject).HasMaxLength(256);
            b.HasIndex(x => x.ExpiresAt);
            b.HasOne<WorkRoomRecord>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
