using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>What belongs to a player: saves, preferences, name, likes, bookmarks, collections and what they
/// have read of their notifications.</summary>
internal static class PlayerModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<WorkSaveRecord>(b =>
        {
            b.ToTable("WorkSaves");
            b.HasKey(x => new { x.WorkId, x.Subject, x.Slot });
            // A player's saves across works (My saves, export, deletion).
            b.HasIndex(x => x.Subject);
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.Slot).HasMaxLength(64);
            // As in WorkPreferences and WorkRoomMessages: a work's text can hold a NUL or half of an emoji, which jsonb refuses.
            b.Property(x => x.DataJson).HasColumnType("json").IsRequired();
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkSaveMutationRecord>(b =>
        {
            b.ToTable("WorkSaveMutations");
            b.HasKey(x => new { x.WorkId, x.Subject, x.RequestKey });
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.RequestKey).HasMaxLength(128);
            b.Property(x => x.Slot).HasMaxLength(64);
            b.Property(x => x.DataSha256).HasMaxLength(64);
            b.Property(x => x.Precondition).HasMaxLength(64);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.CreatedAt);
        });
        model.Entity<WorkPreferencesRecord>(b =>
        {
            b.HasKey(x => new { x.WorkId, x.Subject });
            b.Property(x => x.Subject).HasMaxLength(256);
            b.Property(x => x.DataJson).HasColumnType("json");
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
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
        model.Entity<WorkLikeRecord>(b =>
        {
            // Counted per work (the key's prefix); erased per player (the subject's index).
            b.HasKey(x => new { x.WorkId, x.Subject });
            b.Property(x => x.Subject).HasMaxLength(256);
            b.HasIndex(x => x.Subject);
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<BookmarkRecord>(b =>
        {
            b.ToTable("Bookmarks");
            b.HasKey(x => new { x.Owner, x.WorkId });
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId).OnDelete(DeleteBehavior.Cascade);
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
        });
        model.Entity<SavedCollectionRecord>(b =>
        {
            b.ToTable("SavedCollections");
            b.HasKey(x => new { x.Owner, x.CollectionId });
            b.HasOne<ExhibitionRecord>().WithMany().HasForeignKey(x => x.CollectionId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
