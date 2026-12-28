using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>What belongs to a player: saves, preferences, name, likes, bookmarks, collections and what they
/// have read of their notifications.</summary>
internal static class PlayerModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<GameSaveRecord>(b =>
        {
            b.ToTable("GameSaves");
            b.HasKey(x => new { x.GameId, x.Subject, x.Slot });
            // A player's saves across games (My saves, export, deletion).
            b.HasIndex(x => x.Subject);
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.Slot).HasMaxLength(64);
            // As in GamePreferences and GameRoomMessages: a game's text can hold a NUL or half of an emoji, which jsonb refuses.
            b.Property(x => x.DataJson).HasColumnType("json").IsRequired();
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<GameSaveMutationRecord>(b =>
        {
            b.ToTable("GameSaveMutations");
            b.HasKey(x => new { x.GameId, x.Subject, x.RequestKey });
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.RequestKey).HasMaxLength(128);
            b.Property(x => x.Slot).HasMaxLength(64);
            b.Property(x => x.DataSha256).HasMaxLength(64);
            b.Property(x => x.Precondition).HasMaxLength(64);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.CreatedAt);
        });
        model.Entity<GamePreferencesRecord>(b =>
        {
            b.HasKey(x => new { x.GameId, x.Subject });
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.DataJson).HasColumnType("json");
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<NamedPlayerRecord>(b =>
        {
            b.HasKey(x => x.Subject);
            b.Property(x => x.Subject).HasMaxLength(256);
        });
        model.Entity<NotificationStateRecord>(b =>
        {
            b.HasKey(x => x.Subject);
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.Editing).HasColumnType("character varying(64)[]").HasDefaultValueSql("'{}'");
            // Who edits a workspace with news, for the emails.
            b.HasIndex(x => x.Editing).HasMethod("gin");
        });
        model.Entity<NotificationReadRecord>(b =>
        {
            b.HasKey(x => new { x.Subject, x.ItemId });
            b.Property(x => x.Subject).HasMaxLength(256);
        });
        model.Entity<GameLikeRecord>(b =>
        {
            // Counted per game (the key's prefix); erased per player (the subject's index).
            b.HasKey(x => new { x.GameId, x.Subject });
            b.Property(x => x.Subject).HasMaxLength(256);
            b.HasIndex(x => x.Subject);
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<BookmarkRecord>(b =>
        {
            b.ToTable("Bookmarks");
            b.HasKey(x => new { x.Owner, x.GameId });
            b.HasOne<GameRecord>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<ExhibitionRecord>(b =>
        {
            b.ToTable("Exhibitions");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.Owner, x.UpdatedAt });
            b.HasIndex(x => new { x.Visibility, x.UpdatedAt });
            b.Property(x => x.Revision).IsConcurrencyToken();
            b.Property(x => x.Color).HasMaxLength(TitleColor.Length).HasDefaultValue("");
            b.Property(x => x.WorkIds).HasDefaultValueSql("'{}'");
            b.Property(x => x.Kinds).HasDefaultValueSql("'{}'");
        });
        model.Entity<SavedCollectionRecord>(b =>
        {
            b.ToTable("SavedCollections");
            b.HasKey(x => new { x.Owner, x.CollectionId });
            b.HasOne<ExhibitionRecord>().WithMany().HasForeignKey(x => x.CollectionId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
