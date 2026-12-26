using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Scoreboards, achievements, rooms and live connections.</summary>
internal static class GameServicesModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<GameBoardRecord>(b =>
        {
            b.HasKey(x => new { x.GameId, x.Board });
            b.Property(x => x.Board).HasMaxLength(32);
            b.Property(x => x.Title).HasMaxLength(320);
            b.Property(x => x.Order).HasMaxLength(16);
            b.Property(x => x.Format).HasMaxLength(16);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<GameScoreRecord>(b =>
        {
            b.HasKey(x => new { x.GameId, x.Preview, x.Board, x.Subject });
            b.Property(x => x.Board).HasMaxLength(32);
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.PlayerId).HasMaxLength(32);
            b.HasIndex(x => new { x.GameId, x.Preview, x.Board, x.Score });
            // Someone's scores in every game: whether they have a page here, and erasing their data.
            b.HasIndex(x => x.Subject);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
            // A board's scores go with it.
            b.HasOne<GameBoardRecord>().WithMany().HasForeignKey(x => new { x.GameId, x.Board })
                .OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<GameAchievementUnlockRecord>(b =>
        {
            b.HasKey(x => new { x.GameId, x.Preview, x.SubjectHash, x.Achievement });
            b.Property(x => x.SubjectHash).HasMaxLength(64);
            b.Property(x => x.Achievement).HasMaxLength(32);
            // Erasing a player's data finds their unlocks by hash.
            b.HasIndex(x => x.SubjectHash);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<GameRoomRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Creator).HasMaxLength(256);
            b.HasIndex(x => new { x.GameId, x.Preview, x.ExpiresAt });
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<GameRoomPlayerRecord>(b =>
        {
            b.HasKey(x => new { x.RoomId, x.Subject });
            b.Property(x => x.Subject).HasMaxLength(256);
            // A player's rooms, for erasing their data.
            b.HasIndex(x => x.Subject);
            b.HasOne<GameRoomRecord>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<GameRoomMessageRecord>(b =>
        {
            b.HasKey(x => new { x.RoomId, x.Sequence });
            b.Property(x => x.PlayerId).HasMaxLength(32);
            b.Property(x => x.RequestId).HasMaxLength(64);
            b.Property(x => x.DataJson).HasColumnType("json");
            // A retried message is found by its sender and request id (and a player's messages, for erasing them).
            b.HasIndex(x => new { x.RoomId, x.PlayerId, x.RequestId }).IsUnique();
            b.HasIndex(x => x.PlayerId);
            b.HasOne<GameRoomRecord>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<GameSocketTicketRecord>(b =>
        {
            b.HasKey(x => x.Hash);
            b.Property(x => x.Hash).HasMaxLength(64);
            b.Property(x => x.Subject).HasMaxLength(256);
            b.HasIndex(x => x.ExpiresAt);
            b.HasOne<GameRoomRecord>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
