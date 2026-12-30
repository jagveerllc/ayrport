using Microsoft.EntityFrameworkCore;
using Npgsql;
using Ayrport.Application.Delivery;
using Ayrport.Application.GameServices;
using Ayrport.Domain.Access;
using Ayrport.Application.Publishing;

namespace Ayrport.Infrastructure.Database;

public sealed class GameletLaunchStore(AyrportDbContext db, IGameAchievementStore achievements, StoryOptions stories) : IGameletLaunchStore
{
    // A release switch immediately hides removed or changed challenges without erasing progression.
    // The feed filters by the same rule before drawing a shuffle round.
    private IQueryable<GameletRevisionRecord> Eligible(bool preview = false, bool challenge = false) =>
        from r in db.GameletRevisions.AsNoTracking()
        join t in db.Gamelets on r.GameletId equals t.Id
        join g in db.Games on t.GameId equals g.Id
        join b in db.GameReleases on g.ActiveReleaseId equals b.Id
        where b.GameId == g.Id && b.IsValidated && db.Set<ReleaseGameletRecord>().Any(d =>
            d.ReleaseId == b.Id && d.Slug == t.Slug && d.Sha256 == r.Sha256 &&
            (!challenge || d.Mode == null || d.Mode == "challenge") &&
            (g.Kind == "game" && (b.ArtifactJson != null
                ? d.Mode != null && r.ReleaseId == b.Id
                : d.Mode == null && r.ReleaseId == null && d.RouteId == null) ||
             g.Kind == "story" && stories.Reading && stories.Excerpts && r.ReleaseId == b.Id &&
             d.RouteId != null && (preview || stories.Discovery &&
                 (d.Suitability == ContentRating.General || g.LiveSuitability != ContentRating.General))))
        select r;

    // The exact revision must still belong to the requested gamelet, even for a Studio preview.
    private IQueryable<GameletEntry> Visible(Guid gameId, Guid? cardId, Guid revisionId,
        bool preview, string? keyWorkspace) =>
        from r in Eligible(preview)
        join t in db.Gamelets on r.GameletId equals t.Id
        join g in db.Games on t.GameId equals g.Id
        join d in db.Set<ReleaseGameletRecord>()
            on new { ReleaseId = g.ActiveReleaseId!.Value, t.Slug } equals new { d.ReleaseId, d.Slug }
        where (cardId == null || t.Id == cardId) && t.GameId == gameId && t.RetiredAt == null &&
              r.Id == revisionId && g.RetiredAt == null && g.HiddenAt == null &&
              (keyWorkspace == null || g.WorkspaceId == keyWorkspace) &&
              (preview || t.ActiveRevisionId == r.Id && g.IsPublished && g.Audience == GameAudience.Public)
        select new GameletEntry(t.Slug, g.ActiveReleaseId!.Value,
            d.Mode == null && g.Kind == "game" ? db.ReleaseFiles
                .Where(f => f.ReleaseId == g.ActiveReleaseId && f.Path == "index.pck")
                .Select(f => (long?)f.Bytes).FirstOrDefault() : null, g.Kind == "story",
            db.ReleaseFiles.Any(f => f.ReleaseId == g.ActiveReleaseId && f.Bytes > 0 &&
                f.Path == (d.Mode != null ? "previews/" : g.Kind == "story" ? "excerpts/" : "gamelets/") + t.Slug + "/index.html"),
            d.Mode == null ? db.ReleaseFiles.Where(f => f.ReleaseId == g.ActiveReleaseId && f.Path == "gamelets/" + t.Slug + "/index.pck")
                .Select(f => (long?)f.Bytes).FirstOrDefault() : null, d.Mode, d.RouteId);

    public Task<GameletEntry?> ResolveAsync(GameletAttempt attempt, string? keyWorkspace, CancellationToken ct) =>
        Visible(attempt.GameId, attempt.GameletId, attempt.RevisionId, attempt.Preview, keyWorkspace)
            .SingleOrDefaultAsync(ct);

    // The same visibility check runs at Continue and at ticket redemption. A revision has exactly
    // one parent slot. Resolve its declared slug from the server, never from a URL or reader message.
    public async Task<string?> ContinuationAsync(Guid storyId, Guid releaseId, Guid? excerptId, Guid revisionId,
        bool preview, CancellationToken ct)
    {
        var entry = await Visible(storyId, excerptId, revisionId, preview, null).SingleOrDefaultAsync(ct);
        if (entry == null || entry.ReleaseId != releaseId) return null;
        if (entry.Excerpt) return entry.Slug;
        return entry is { Mode: "continue", Available: true } ? entry.RouteId : null;
    }

    public async Task<bool> AddAsync(GameletAttempt attempt, string ticketHash, CancellationToken ct)
    {
        db.GameletLaunches.Add(new GameletLaunchRecord
        {
            Id = attempt.Id, Subject = attempt.Subject, GameId = attempt.GameId, GameletId = attempt.GameletId,
            RevisionId = attempt.RevisionId, Preview = attempt.Preview, IssuedAt = attempt.IssuedAt,
            ExpiresAt = attempt.ExpiresAt, TicketHash = ticketHash, ReleaseId = attempt.ReleaseId,
            ApprovedNotice = attempt.ApprovedNotice
        });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            // The publisher withdrew this revision while access was being checked.
            return false;
        }
        return true;
    }

    public Task<GameletAttempt?> FindAsync(Guid launchId, string hash, bool ticket, DateTimeOffset now, CancellationToken ct)
    {
        var earliest = now - LaunchTokens.TicketLifetime;
        var rows = db.GameletLaunches.AsNoTracking().Where(l => l.Id == launchId && l.ExpiresAt > now);
        rows = ticket
            ? rows.Where(l => l.TicketHash == hash && l.RedeemedAt == null && l.IssuedAt > earliest)
            : rows.Where(l => l.SessionHash == hash && l.RedeemedAt != null);
        return rows.Select(l => new GameletAttempt(l.Id, l.GameId, l.GameletId, l.RevisionId,
            l.Subject, l.Preview, l.IssuedAt, l.ExpiresAt, l.ReleaseId, l.ApprovedNotice)).SingleOrDefaultAsync(ct);
    }

    public async Task<bool> RedeemAsync(Guid launchId, string sessionHash, DateTimeOffset now, CancellationToken ct)
    {
        var earliest = now - LaunchTokens.TicketLifetime;
        return await db.GameletLaunches.Where(l => l.Id == launchId && l.RedeemedAt == null &&
                l.IssuedAt > earliest && l.ExpiresAt > now)
            .ExecuteUpdateAsync(q => q.SetProperty(l => l.SessionHash, sessionHash)
                .SetProperty(l => l.RedeemedAt, now), ct) == 1;
    }

    public async Task<bool> ServedAsync(Guid id, DateTimeOffset now, CancellationToken ct) =>
        await db.GameletLaunches.Where(l => l.Id == id && l.RedeemedAt != null && l.ExpiresAt > now)
            .ExecuteUpdateAsync(q => q.SetProperty(l => l.ServedAt, l => l.ServedAt ?? now), ct) == 1;

    public async Task MarkGameServedAsync(Guid launchId, DateTimeOffset now, CancellationToken ct) =>
        await db.GameLaunches.Where(l => l.Id == launchId && !l.Preview && l.Subject != null &&
            l.RedeemedAt != null && l.SessionExpiresAt > now && l.ServedAt == null)
            .ExecuteUpdateAsync(q => q.SetProperty(l => l.ServedAt, now), ct);

    public async Task<GameletProgress> ProgressAsync(Guid gameId, string subject, CancellationToken ct)
    {
        var eligible = Eligible(challenge: true);
        var cards = await db.Gamelets.AsNoTracking()
            .Where(t => t.GameId == gameId && t.RetiredAt == null && eligible.Any(r => r.Id == t.ActiveRevisionId))
            .OrderBy(t => t.Slot)
            .Select(t => new { t.Id, Won = db.GameletCompletions.Any(c => c.GameletId == t.Id && c.Subject == subject) })
            .ToListAsync(ct);
        return new(gameId, cards.Where(t => t.Won).Select(t => t.Id).ToArray(), cards.Count);
    }

    public async Task<GameletWin?> WinAsync(Guid gameId, Guid gameletId, Guid launchId, string subject,
        DateTimeOffset now, CancellationToken ct)
    {
        var attempt = await db.GameletLaunches.AsNoTracking().SingleOrDefaultAsync(l => l.Id == launchId &&
            l.GameId == gameId && l.GameletId == gameletId && l.Subject == subject && !l.Preview &&
            l.ServedAt != null && l.ExpiresAt > now, ct);
        if (attempt == null) return null;
        return await CompleteAsync(gameId, gameletId, attempt.RevisionId, attempt.ReleaseId,
            launchId, subject, now, ct);
    }

    public async Task<GameletWin?> WinInGameAsync(Guid gameId, string slug, Guid launchId, string subject,
        DateTimeOffset now, CancellationToken ct)
    {
        // Only a regular session that received the entire index can report a menu victory.
        // The player supplies a slug, never a release, revision, achievement or account ID.
        var delivered = await (
            from l in db.GameLaunches.AsNoTracking()
            join t in db.Gamelets on l.GameId equals t.GameId
            where l.Id == launchId && l.GameId == gameId && l.Subject == subject && !l.Preview &&
                  l.SessionHash != null && l.RedeemedAt != null && l.ServedAt != null && l.SessionExpiresAt > now &&
                  t.Slug == slug && t.RetiredAt == null && t.ActiveRevisionId != null
            select new { l.ReleaseId, t.Id, t.ActiveRevisionId }).SingleOrDefaultAsync(ct);
        if (delivered?.ActiveRevisionId is not { } revisionId) return null;
        return await CompleteAsync(gameId, delivered.Id, revisionId, delivered.ReleaseId,
            null, subject, now, ct);
    }

    private async Task<GameletWin?> CompleteAsync(Guid gameId, Guid gameletId, Guid revisionId, Guid releaseId,
        Guid? exploreLaunchId, string subject, DateTimeOffset now, CancellationToken ct)
    {
        // Publication and gamelet replacement take locks in this order. Re-read the active revision
        // and the parent's definitions inside the same transaction as the one-time reward.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var game = await db.Games.FromSqlInterpolated(
                $"SELECT *, xmin FROM \"Games\" WHERE \"Id\" = {gameId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (game is not { Kind: "game", IsPublished: true, Audience: GameAudience.Public, RetiredAt: null,
            HiddenAt: null, ActiveReleaseId: not null }) return null;
        var card = await db.Gamelets.FromSqlInterpolated(
                $"SELECT * FROM \"Gamelets\" WHERE \"Id\" = {gameletId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (card == null || card.GameId != gameId || card.ActiveRevisionId != revisionId ||
            card.RetiredAt != null) return null;
        var revision = await Eligible(challenge: true)
            .SingleOrDefaultAsync(r => r.Id == revisionId && r.GameletId == gameletId, ct);
        if (revision == null || releaseId != game.ActiveReleaseId) return null;

        if (exploreLaunchId is { } launchId &&
            await db.GameletLaunches.Where(l => l.Id == launchId && l.Subject == subject && l.ExpiresAt > now)
                .ExecuteUpdateAsync(q => q.SetProperty(l => l.CompletedAt, l => l.CompletedAt ?? now), ct) != 1)
            return null;
        var added = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "GameletCompletions" ("GameId","GameletId","Subject","RevisionId","CompletedAt")
            VALUES ({gameId},{gameletId},{subject},{revisionId},{now})
            ON CONFLICT ("Subject","GameletId") DO NOTHING
            """, ct);
        string? award = null;
        if (added == 1 && revision.AchievementId is { } id &&
            GameAchievements.Parse(game.LiveAchievementsJson).Any(a => a.Id == id))
        {
            var unlock = await achievements.UnlockAsync(gameId, false, subject, id, now, ct);
            if (unlock.Newly) award = id;
        }
        await transaction.CommitAsync(ct);
        return new(gameId, gameletId, true, added == 1, award);
    }
}
