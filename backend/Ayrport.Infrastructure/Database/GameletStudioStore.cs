using Ayrport.Application.Gamelets;
using Ayrport.Application.GameServices;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class GameletStudioStore(AyrportDbContext db) : IGameletStudio
{
    private async Task<Guid?> ActiveAsync(Guid gameId, CancellationToken ct) =>
        await (from g in db.Games
               join b in db.GameReleases on g.ActiveReleaseId equals b.Id
               where g.Id == gameId && b.GameId == gameId && b.IsValidated
               select g.ActiveReleaseId).SingleOrDefaultAsync(ct);

    public async Task<GameletList> ListAsync(Guid gameId, CancellationToken ct)
    {
        var game = await db.Games.AsNoTracking().SingleAsync(g => g.Id == gameId, ct);
        var release = await ActiveAsync(gameId, ct);
        var declarations = await db.Set<ReleaseGameletRecord>().AsNoTracking()
            .Where(d => d.ReleaseId == release).OrderBy(d => d.Position).ToListAsync(ct);
        var slots = await db.Gamelets.AsNoTracking().Where(t => t.GameId == gameId && t.RetiredAt == null)
            .OrderBy(t => t.Slot).ToListAsync(ct);
        var ids = slots.Select(t => t.Id).ToArray();
        var revisions = (await db.GameletRevisions.AsNoTracking().Where(r => ids.Contains(r.GameletId))
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).ToListAsync(ct))
            .ToLookup(r => r.GameletId);
        var items = slots.Select(t => View(game, t, revisions[t.Id], release, declarations.Find(d => d.Slug == t.Slug))).ToArray();
        // A retired slot frees capacity, but its slug remains reserved. Only identify reserved names
        // currently declared by this title, never expose unrelated history.
        var declared = declarations.Select(d => d.Slug).ToArray();
        var retired = declared.Length > 0
            ? await db.Gamelets.AsNoTracking()
                .Where(t => t.GameId == gameId && t.RetiredAt != null && declared.Contains(t.Slug))
                .OrderBy(t => t.Slug).Select(t => t.Slug).ToArrayAsync(ct)
            : null;
        return new(GameletStudioHandler.MaxGamelets, items, release, declarations.Select(d => d.Declaration()).ToArray(),
            retired is { Length: > 0 } ? retired : null);
    }

    private static bool Matches(ReleaseGameletRecord declaration, bool story) =>
        declaration.Mode is not null ? !story : (declaration.RouteId is not null) == story;

    private static bool Current(ReleaseGameletRecord? declaration, bool story, GameletRevisionRecord revision) =>
        declaration is not null && Matches(declaration, story) && revision.Sha256 == declaration.Sha256 &&
        revision.ReleaseId == (story || declaration.Mode is not null ? declaration.ReleaseId : (Guid?)null);

    private static GameletView View(GameRecord game, GameletRecord slot, IEnumerable<GameletRevisionRecord> revisions,
        Guid? release, ReleaseGameletRecord? declaration) =>
        new(slot.Id, slot.GameId, slot.Slug, slot.StateToken, slot.ActiveRevisionId, revisions.Select(r =>
        {
            var excerpt = game.Kind == "story";
            var available = Current(declaration, excerpt, r) && declaration?.ReleaseId == release;
            return new RevisionView(r.Id, r.Title, r.Objective, r.DurationSeconds, r.AchievementId, r.Sha256,
                r.CreatedAt, excerpt ? "excerpt" : "project", available, !excerpt ? null : !available
                    ? "Review the declaration in the current version." : Blocked(game, declaration));
        }).ToArray());

    private static string? Blocked(GameRecord game, ReleaseGameletRecord? declaration)
    {
        if (game.HiddenAt != null) return "A moderator has hidden this story.";
        if (!game.IsPublished || game.Audience != GameAudience.Public)
            return "Publish the story publicly before approving this excerpt.";
        // A story with mature themes asks before it opens. One without can't warn about its scene.
        if (game.LiveSuitability == ContentRating.General && declaration?.Suitability != ContentRating.General)
            return "This excerpt has mature themes, and its story doesn't say that it has.";
        return null;
    }

    public async Task<GameletAnswer> SaveAsync(ChangeGamelet change, DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Lock the parent before checking its release, so a concurrent activation cannot swap in new metadata.
        var game = await db.Games.FromSqlInterpolated(
            $"SELECT *, xmin FROM \"Games\" WHERE \"Id\" = {change.GameId} FOR NO KEY UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (game?.WorkspaceId != change.WorkspaceId || game.RetiredAt != null ||
            game.Kind != (change.Story ? "story" : "game")) return GameletResult.Missing;
        if (game.HiddenAt != null) return GameletResult.Held;
        var create = change.Action == GameletChange.Create;
        var requested = change.Draft?.Slug;
        var slot = await db.Gamelets.SingleOrDefaultAsync(t => t.GameId == change.GameId &&
            (create ? t.Slug == requested : t.Id == change.GameletId), ct);
        if (slot?.RetiredAt != null) return create ? GameletResult.Conflict : GameletResult.Missing;
        if (!create && slot is null) return GameletResult.Missing;
        var slug = create ? requested! : slot!.Slug;
        var release = await ActiveAsync(game.Id, ct);
        var declaration = await db.Set<ReleaseGameletRecord>().AsNoTracking()
            .SingleOrDefaultAsync(d => d.ReleaseId == release && d.Slug == slug, ct);
        var versions = slot is null ? [] : await db.GameletRevisions.AsNoTracking().Where(r => r.GameletId == slot.Id)
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).ToListAsync(ct);
        if (change.Draft is { } draft)
        {
            if (draft.ReleaseId != release) return GameletResult.Conflict;
            if (declaration is null || !Matches(declaration, change.Story) ||
                declaration.AchievementId is { } id &&
                !GameAchievements.Parse(game.AchievementsJson).Any(a => a.Id == id))
                return GameletResult.Invalid;
            if (slot != null && versions.FirstOrDefault() is { } last && Current(declaration, change.Story, last))
                return new(GameletResult.Ok, View(game, slot, versions, release, declaration));
        }
        if (create)
        {
            if (slot != null) return GameletResult.Conflict;
            var occupied = await db.Gamelets.Where(t => t.GameId == change.GameId && t.RetiredAt == null)
                .Select(t => t.Slot).ToArrayAsync(ct);
            var next = Enumerable.Range(1, GameletStudioHandler.MaxGamelets).Except(occupied).FirstOrDefault();
            if (next == 0) return GameletResult.Limit;
            slot = new GameletRecord
            {
                Id = Guid.NewGuid(), GameId = change.GameId, Slug = slug, Slot = next, CreatedAt = now
            };
            db.Gamelets.Add(slot);
        }
        else if (slot!.StateToken != change.StateToken) return GameletResult.Conflict;

        var hadApprovedPreview = slot.ActiveRevisionId != null && declaration?.Mode != null;
        if (change.Draft != null && declaration != null)
        {
            var revision = new GameletRevisionRecord
            {
                Id = Guid.NewGuid(), GameletId = slot.Id, Title = declaration.Title, Objective = declaration.Objective,
                AchievementId = declaration.AchievementId, DurationSeconds = declaration.DurationSeconds,
                ReleaseId = change.Story || declaration.Mode is not null ? release : null,
                Sha256 = declaration.Sha256, CreatedAt = now
            };
            db.GameletRevisions.Add(revision);
            versions.Insert(0, revision);
        }
        else if (change.Action == GameletChange.Publish)
        {
            if (change.RevisionId is { } id)
            {
                var revision = versions.Find(r => r.Id == id);
                if (revision is null) return GameletResult.Missing;
                if (!game.IsPublished || game.Audience != GameAudience.Public ||
                    !Current(declaration, change.Story, revision) ||
                    change.Story && Blocked(game, declaration) != null)
                    return GameletResult.Conflict;
                if (revision.AchievementId is { } award &&
                    !GameAchievements.Parse(game.LiveAchievementsJson).Any(a => a.Id == award))
                    return GameletResult.Invalid;
            }
            slot.ActiveRevisionId = change.RevisionId;
        }
        else
        {
            slot.ActiveRevisionId = null;
            slot.RetiredAt = now;
        }
        slot.StateToken = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
        if (slot.RetiredAt != null)
            await db.GameletRevisions.Where(r => r.GameletId == slot.Id).ExecuteDeleteAsync(ct);
        // Keep withdrawal durable even if a client leaves as an approved preview is removed.
        if (game.CreatorSale && game.CreatorProduct is { } product &&
            game.ActiveReleaseId is { } activeRelease && slot.ActiveRevisionId is null &&
            change.Action is GameletChange.Retire or GameletChange.Publish &&
            (hadApprovedPreview || change.Story && !await TitleBindings.HasExcerptAsync(db, game.Id, activeRelease, ct)))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "CreatorWithdrawals" ("Product", "Title", "Release")
                VALUES ({product}, {game.Id}, {activeRelease})
                """, ct);
        await tx.CommitAsync(ct);
        return new(GameletResult.Ok, View(game, slot, versions, release, declaration));
    }
}
