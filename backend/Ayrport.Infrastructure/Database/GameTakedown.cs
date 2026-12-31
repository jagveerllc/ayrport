using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Takes games down for good, in the caller's transaction: when the publisher deletes one (<see cref="GameRetirement"/>),
/// and when Accounts says that their workspace was deleted (<see cref="EraseWorkspaceAsync"/>). They are never served,
/// edited or shared again, and what the publisher made is erased: the cleanup workers delete the files of the releases,
/// images and recordings within minutes. The rows stay, because saves, scores, achievements and likes belong to the
/// players.
/// </summary>
public static class GameTakedown
{
    /// <summary>
    /// Takes games down. It can be done again. One that was ever published keeps its slug, so that an old link never leads
    /// to another game. Its title stays only beside saves.
    /// </summary>
    public static async Task EraseAsync(AyrportDbContext db, Guid[] games, DateTimeOffset now, CancellationToken ct)
    {
        var erased = db.Games.Where(g => games.Contains(g.Id));
        await erased.Where(g => g.Kind != PublicationKinds.Game).ExecuteUpdateAsync(set => set
            .SetProperty(g => g.Work, new WorkMetadata()).SetProperty(g => g.LiveWork, new WorkMetadata()), ct);
        await erased.ExecuteUpdateAsync(set => set
            .SetProperty(g => g.IsPublished, false)
            .SetProperty(g => g.Audience, GameAudience.Private)
            .SetProperty(g => g.ActiveReleaseId, (Guid?)null)
            .SetProperty(g => g.Slug, g => g.FirstPublishedAt == null ? g.Id.ToString() : g.Slug)
            .SetProperty(g => g.Title, "")
            .SetProperty(g => g.LiveTitle, g => db.GameSaves.Any(s => s.GameId == g.Id) ? g.LiveTitle : "")
            .SetProperty(g => g.LiveNames, "")
            .SetProperty(g => g.Description, "").SetProperty(g => g.LiveDescription, "")
            .SetProperty(g => g.Controls, "").SetProperty(g => g.LiveControls, "")
            .SetProperty(g => g.ContentNotes, "").SetProperty(g => g.LiveContentNotes, "")
            .SetProperty(g => g.SupportUrl, "").SetProperty(g => g.LiveSupportUrl, "")
            .SetProperty(g => g.Color, "").SetProperty(g => g.LiveColor, "")
            .SetProperty(g => g.Tags, Array.Empty<string>()).SetProperty(g => g.LiveTags, Array.Empty<string>())
            .SetProperty(g => g.AchievementsJson, (string?)null).SetProperty(g => g.LiveAchievementsJson, (string?)null)
            .SetProperty(g => g.RetiredAt, g => g.RetiredAt ?? now)
            .SetProperty(g => g.UpdatedAt, now), ct);
        // Uploads first: one that is just becoming a release is waited for, and then its release goes too.
        await EndAsync(db, games, now, ct);
        await db.GameReleases.Where(r => games.Contains(r.GameId))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsValidated, false)
                .SetProperty(r => r.NativeJson, (string?)null).SetProperty(r => r.NativeBytes, 0L)
                .SetProperty(r => r.ArtifactJson, (string?)null)
                .SetProperty(r => r.StoryManifestJson, (string?)null)
                .SetProperty(r => r.Version, (string?)null).SetProperty(r => r.Notes, (string?)null), ct);
        await db.Set<ReleaseGameletRecord>()
            .Where(d => db.GameReleases.Any(r => r.Id == d.ReleaseId && games.Contains(r.GameId))).ExecuteDeleteAsync(ct);
        await db.GameMedia.Where(m => games.Contains(m.GameId!.Value) && m.DeletedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.DeletedAt, now), ct);
        await db.GameBoards.Where(b => games.Contains(b.GameId))
            .ExecuteUpdateAsync(set => set.SetProperty(b => b.Title, (string?)null), ct);
        await db.GamePlays.Where(p => games.Contains(p.GameId)).ExecuteDeleteAsync(ct);
        await db.GamePlayDays.Where(d => games.Contains(d.GameId)).ExecuteDeleteAsync(ct);
        await db.GameDayPlayers.Where(p => games.Contains(p.GameId)).ExecuteDeleteAsync(ct);
        await db.GameErrors.Where(e => games.Contains(e.GameId)).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// The workspaces that something is left of: up to <paramref name="limit"/> of their IDs, in order, after
    /// <paramref name="after"/>. One leaves the list with <see cref="EraseWorkspaceAsync"/>, and is back when a
    /// request that was under way then has added something.
    /// </summary>
    public static async Task<IReadOnlyList<string>> WorkspacesAsync(AyrportDbContext db, string? after, int limit,
        CancellationToken ct) =>
        await db.Games.Where(g => g.RetiredAt == null || db.GameReleases.Any(r => r.GameId == g.Id && r.IsValidated))
            .Select(g => g.WorkspaceId)
            .Union(db.ArtifactTests.Select(t => t.WorkspaceId))
            .Union(db.WorkspaceAssets.Select(a => a.WorkspaceId))
            .Union(db.Downloads.Select(u => u.WorkspaceId))
            .Union(db.WorkspaceRetention.Select(w => w.WorkspaceId))
            .Where(id => after == null || string.Compare(id, after) > 0)
            .OrderBy(id => id).Take(limit).ToListAsync(ct);

    /// <summary>
    /// Erases a workspace that Accounts says was deleted: its games, downloads and retention record. It can be done
    /// again.
    /// </summary>
    public static async Task EraseWorkspaceAsync(AyrportDbContext db, string workspaceId, DateTimeOffset now,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await WorkspaceQuotaLock.AcquireAsync(db, workspaceId, ct);
        // The cleanup sweep removes unreferenced objects, including any unfinished reservations.
        await db.WorkspaceAssets.Where(a => a.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        var games = await db.Games.Where(g => g.WorkspaceId == workspaceId).Select(g => g.Id).ToArrayAsync(ct);
        await EraseAsync(db, games, now, ct);
        await db.Set<MediaCharge>().Where(c => c.Workspace == MediaCharge.Hash(workspaceId))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Workspace, (string?)null), ct);
        await ProviderAdmission.ForgetWorkspaceAsync(db, workspaceId, ct);
        await db.Downloads.Where(u => u.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        await db.WorkspaceRetention.Where(w => w.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Ends what is under way: drafts, uploads, works that wait for files, the conversation, jams, shares and invitations, gamelets,
    /// launches, socket tickets and rooms (their presence and messages go with them).
    /// </summary>
    private static async Task EndAsync(AyrportDbContext db, Guid[] games, DateTimeOffset now, CancellationToken ct)
    {
        // Remove the retiring title's own records. Grants already accepted by other titles
        // carry independent evidence and must keep their credit and restrictions.
        await db.RemixGrants.Where(g => games.Contains(g.SourceGameId)).ExecuteDeleteAsync(ct);
        await db.RemixCopies.Where(c => games.Contains(c.GameId)).ExecuteDeleteAsync(ct);
        await db.Set<GameComment>().Where(c => games.Contains(c.GameId)).ExecuteDeleteAsync(ct);
        await db.Set<DiscussionSetting>().Where(s => games.Contains(s.GameId)).ExecuteDeleteAsync(ct);
        await db.GameUploads.Where(u => games.Contains(u.GameId) &&
                (u.Status == GameUploadStatus.Pending || u.Status == GameUploadStatus.Processing))
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, GameUploadStatus.Failed)
                .SetProperty(u => u.ErrorCode, PackageRejections.GameRetired)
                .SetProperty(u => u.FinishedAt, now), ct);
        await db.GameUploads.Where(u => games.Contains(u.GameId) && u.Version != null)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Version, (string?)null), ct);
        await db.Set<MediaJob>().Where(j => games.Contains(j.GameId)).ExecuteDeleteAsync(ct);
        await db.PendingWorks.Where(w => games.Contains(w.GameId)).ExecuteDeleteAsync(ct);
        await db.ProjectSources.Where(s => games.Contains(s.GameId)).ExecuteDeleteAsync(ct);
        await db.WorkDrafts.Where(d => games.Contains(d.GameId)).ExecuteDeleteAsync(ct);
        await db.WorkDraftFiles.Where(f => games.Contains(f.GameId))
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.ExpiresAt, now), ct);
        await db.AudioAssets.Where(a => games.Contains(a.GameId) && a.CompletedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.Status, "Failed")
                .SetProperty(a => a.CompletedAt, now), ct);
        // It leaves the jams it was in, with the votes for it.
        await db.JamEntries.Where(e => games.Contains(e.GameId)).ExecuteDeleteAsync(ct);
        await db.GamePlayGrants.Where(g => games.Contains(g.GameId)).ExecuteDeleteAsync(ct);
        await db.GameShareInvitations.Where(i => games.Contains(i.GameId)).ExecuteDeleteAsync(ct);
        // The slots stay: progress is keyed by them.
        var slots = db.Gamelets.Where(t => games.Contains(t.GameId));
        var revisions = db.GameletRevisions.Where(r => slots.Select(t => t.Id).Contains(r.GameletId));
        await slots.Where(t => t.RetiredAt == null).ExecuteUpdateAsync(set => set
            .SetProperty(t => t.ActiveRevisionId, (Guid?)null).SetProperty(t => t.RetiredAt, now), ct);
        await revisions.ExecuteDeleteAsync(ct);
        await db.ArtifactTests.Where(t => games.Contains(t.GameId)).ExecuteDeleteAsync(ct);
        await db.GameLaunches.Where(l => games.Contains(l.GameId)).ExecuteDeleteAsync(ct);
        await db.GameSocketTickets.Where(t => games.Contains(t.GameId)).ExecuteDeleteAsync(ct);
        await db.GameRooms.Where(r => games.Contains(r.GameId)).ExecuteDeleteAsync(ct);
    }
}

/// <summary>A publisher's deletion of one game (<see cref="IGameRetirement"/>), in a transaction of its own.</summary>
public sealed class GameRetirement(AyrportDbContext db) : IGameRetirement
{
    public async Task<bool> RetireAsync(Guid gameId, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Of two deletions at once, one waits here for the other and then finds it done.
        if (await db.Games.Where(g => g.Id == gameId && g.RetiredAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.RetiredAt, now), ct) == 0)
            return false;
        await GameTakedown.EraseAsync(db, [gameId], now, ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
