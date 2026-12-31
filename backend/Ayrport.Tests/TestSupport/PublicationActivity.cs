using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.TestSupport;

/// <summary>One live challenge plus the player activity a workspace retirement or player erasure reaches.</summary>
internal static class PublicationActivity
{
    public static async Task SeedAsync(AyrportDbContext db, Guid work, string player, DateTimeOffset now)
    {
        var preview = new PreviewRecord
        {
            Id = Guid.NewGuid(), WorkId = work, Name = "five", Mode = "challenge",
            ReleaseId = await db.WorkReleases.Where(r => r.WorkId == work).Select(r => r.Id).FirstAsync()
        };
        db.Previews.Add(preview);
        db.PreviewCompletions.Add(new PreviewCompletionRecord { WorkId = work, PreviewId = preview.Id, Subject = player, CompletedAt = now });
        db.Set<DiscussionSetting>().Add(new DiscussionSetting { WorkId = work, Enabled = true });
        var comment = Guid.NewGuid();
        db.Set<WorkComment>().Add(new WorkComment
        {
            WorkId = work, Id = comment, AuthorSubject = player, Body = player,
            CreatedAt = now, State = "visible", ClientRequestId = Guid.NewGuid()
        });
        db.Set<CommentLike>().Add(new CommentLike { WorkId = work, CommentId = comment, Subject = player });
        await db.SaveChangesAsync();
    }
}
