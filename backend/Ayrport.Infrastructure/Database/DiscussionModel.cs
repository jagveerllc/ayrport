using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class DiscussionSetting
{
    public Guid WorkId { get; set; }
    public bool Enabled { get; set; }
}

public sealed class WorkComment
{
    public Guid WorkId { get; set; }
    public Guid Id { get; set; }
    public Guid? RootId { get; set; }
    public Guid? ReplyToId { get; set; }
    public string? AuthorSubject { get; set; }
    public Guid? ClientRequestId { get; set; }
    public string? Body { get; set; }
    public bool Spoiler { get; set; }

    /// <summary>What the author and the title's creator did: <c>visible</c>, <c>hidden</c> or <c>withdrawn</c>.</summary>
    public required string State { get; set; }

    /// <summary>When a moderator hid it from everyone but its author.</summary>
    public DateTimeOffset? HiddenAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class CommentLike
{
    public Guid WorkId { get; set; }
    public Guid CommentId { get; set; }
    public required string Subject { get; set; }
}

public static class DiscussionModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<DiscussionSetting>(b =>
        {
            b.ToTable("DiscussionSettings");
            b.HasKey(x => x.WorkId);
            b.HasOne<WorkRecord>().WithOne().HasForeignKey<DiscussionSetting>(x => x.WorkId);
        });
        model.Entity<WorkComment>(b =>
        {
            b.ToTable("WorkComments", t =>
            {
                t.HasCheckConstraint("CK_WorkComments_Parent", """
                    ("RootId" IS NULL AND "ReplyToId" IS NULL) OR
                    ("RootId" IS NOT NULL AND "ReplyToId" IS NOT NULL AND "Id" <> "ReplyToId" AND "Id" <> "RootId")
                    """);
                t.HasCheckConstraint("CK_WorkComments_State", """
                    "State" IN ('visible', 'hidden', 'withdrawn')
                    """);
            });
            b.HasKey(x => new { x.WorkId, x.Id });
            b.HasIndex(x => x.Id).IsUnique();
            b.HasOne<WorkRecord>().WithMany().HasForeignKey(x => x.WorkId);
            b.HasOne<WorkComment>().WithMany().HasForeignKey(x => new { x.WorkId, x.RootId })
                .OnDelete(DeleteBehavior.NoAction);
            b.HasOne<WorkComment>().WithMany().HasForeignKey(x => new { x.WorkId, x.ReplyToId })
                .OnDelete(DeleteBehavior.NoAction);
            b.Property(x => x.Body).HasMaxLength(1000);
            b.Property(x => x.Spoiler).HasDefaultValue(false);
            b.Property(x => x.State).HasMaxLength(12);
            b.HasIndex(x => new { x.WorkId, x.RootId, x.CreatedAt, x.Id });
            b.HasIndex(x => new { x.WorkId, x.State });
            b.HasIndex(x => new { x.AuthorSubject, x.CreatedAt });
            b.HasIndex(x => x.CreatedAt);
            b.HasIndex(x => new { x.WorkId, x.AuthorSubject, x.ClientRequestId }).IsUnique();
        });
        model.Entity<CommentLike>(b =>
        {
            b.ToTable("CommentLikes");
            b.HasKey(x => new { x.WorkId, x.CommentId, x.Subject });
            b.HasOne<WorkComment>().WithMany().HasForeignKey(x => new { x.WorkId, x.CommentId });
            b.HasIndex(x => x.Subject);
        });
    }

    // Preserve other players' replies without keeping a copy of erased text, names or mention IDs.
    public static async Task ErasePlayerAsync(AyrportDbContext db, string subject, CancellationToken ct)
    {
        var authored = db.Set<WorkComment>().Where(c => c.AuthorSubject == subject);
        await db.Set<CommentLike>().Where(l => l.Subject == subject ||
            authored.Any(c => c.WorkId == l.WorkId && c.Id == l.CommentId)).ExecuteDeleteAsync(ct);
        await authored.ExecuteUpdateAsync(q => q.SetProperty(c => c.AuthorSubject, (string?)null)
            .SetProperty(c => c.Body, (string?)null).SetProperty(c => c.ClientRequestId, (Guid?)null)
            .SetProperty(c => c.State, "withdrawn"), ct);
    }
}
