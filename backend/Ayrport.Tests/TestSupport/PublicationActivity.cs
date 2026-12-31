using Ayrport.Infrastructure.Database;

namespace Ayrport.Tests.TestSupport;

/// <summary>One live challenge plus the player activity a workspace retirement or player erasure reaches.</summary>
internal static class PublicationActivity
{
    public static async Task SeedAsync(AyrportDbContext db, Guid work, string player, DateTimeOffset now)
    {
        var slot = new PreviewRecord
        {
            Id = Guid.NewGuid(), WorkId = work, Slot = 1, Slug = "five", StateToken = Guid.NewGuid(), CreatedAt = now
        };
        db.Previews.Add(slot);
        var revision = new PreviewRevisionRecord
        {
            Id = Guid.NewGuid(), PreviewId = slot.Id, Title = "Five", Objective = "Tap five stars",
            DurationSeconds = 10, Sha256 = new string('a', 64), CreatedAt = now
        };
        db.PreviewRevisions.Add(revision);
        db.PreviewLaunches.Add(new PreviewLaunchRecord
        {
            Id = Guid.NewGuid(), WorkId = work, PreviewId = slot.Id, RevisionId = revision.Id,
            Subject = player, TicketHash = new string('b', 64), IssuedAt = now, ExpiresAt = now.AddMinutes(30)
        });
        db.PreviewCompletions.Add(new PreviewCompletionRecord
        {
            WorkId = work, PreviewId = slot.Id, RevisionId = revision.Id, Subject = player, CompletedAt = now
        });
        db.Set<DiscussionSetting>().Add(new DiscussionSetting { WorkId = work, Enabled = true });
        var comment = Guid.NewGuid();
        db.Set<WorkComment>().Add(new WorkComment
        {
            WorkId = work, Id = comment, AuthorSubject = player, Body = player,
            CreatedAt = now, State = "visible", ClientRequestId = Guid.NewGuid()
        });
        db.Set<CommentLike>().Add(new CommentLike { WorkId = work, CommentId = comment, Subject = player });
        await db.SaveChangesAsync();
        slot.ActiveRevisionId = revision.Id;
        await db.SaveChangesAsync();
    }
}
