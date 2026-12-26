using Ayrport.Infrastructure.Database;

namespace Ayrport.Tests.TestSupport;

/// <summary>One live challenge plus the player activity a workspace retirement or player erasure reaches.</summary>
internal static class PublicationActivity
{
    public static async Task SeedAsync(AyrportDbContext db, Guid game, string player, DateTimeOffset now)
    {
        var slot = new GameletRecord
        {
            Id = Guid.NewGuid(), GameId = game, Slot = 1, Slug = "five", StateToken = Guid.NewGuid(), CreatedAt = now
        };
        db.Gamelets.Add(slot);
        var revision = new GameletRevisionRecord
        {
            Id = Guid.NewGuid(), GameletId = slot.Id, Title = "Five", Objective = "Tap five stars",
            DurationSeconds = 10, Sha256 = new string('a', 64), CreatedAt = now
        };
        db.GameletRevisions.Add(revision);
        db.GameletLaunches.Add(new GameletLaunchRecord
        {
            Id = Guid.NewGuid(), GameId = game, GameletId = slot.Id, RevisionId = revision.Id,
            Subject = player, TicketHash = new string('b', 64), IssuedAt = now, ExpiresAt = now.AddMinutes(30)
        });
        db.GameletCompletions.Add(new GameletCompletionRecord
        {
            GameId = game, GameletId = slot.Id, RevisionId = revision.Id, Subject = player, CompletedAt = now
        });
        db.Set<DiscussionSetting>().Add(new DiscussionSetting { GameId = game, Enabled = true });
        var comment = Guid.NewGuid();
        db.Set<GameComment>().Add(new GameComment
        {
            GameId = game, Id = comment, AuthorSubject = player, Body = player,
            CreatedAt = now, State = "visible", ClientRequestId = Guid.NewGuid()
        });
        db.Set<CommentLike>().Add(new CommentLike { GameId = game, CommentId = comment, Subject = player });
        await db.SaveChangesAsync();
        slot.ActiveRevisionId = revision.Id;
        await db.SaveChangesAsync();
    }
}
