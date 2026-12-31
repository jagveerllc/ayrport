using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Takes works down for good, in the caller's transaction: when the publisher deletes one (<see cref="WorkRetirement"/>),
/// and when Accounts says that their workspace was deleted (<see cref="EraseWorkspaceAsync"/>). They are never served,
/// edited or shared again, and what the publisher made is erased: the cleanup workers delete the files of the releases,
/// and images within minutes. The rows stay, because saves, scores, achievements and likes belong to the
/// players.
/// </summary>
public static class WorkTakedown
{
    /// <summary>
    /// Takes works down. It can be done again. One that was ever published keeps its slug, so that an old link never leads
    /// to another work. Its title stays only beside saves.
    /// </summary>
    public static async Task EraseAsync(AyrportDbContext db, Guid[] works, DateTimeOffset now, CancellationToken ct)
    {
        var erased = db.Works.Where(g => works.Contains(g.Id));
        await erased.ExecuteUpdateAsync(set => set
            .SetProperty(g => g.IsPublished, false)
            .SetProperty(g => g.Audience, WorkAudience.Private)
            .SetProperty(g => g.ActiveReleaseId, (Guid?)null)
            .SetProperty(g => g.Slug, g => g.FirstPublishedAt == null ? g.Id.ToString() : g.Slug)
            .SetProperty(g => g.Title, "")
            .SetProperty(g => g.LiveTitle, g => db.WorkSaves.Any(s => s.WorkId == g.Id) ? g.LiveTitle : "")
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
        await EndAsync(db, works, now, ct);
        await db.WorkReleases.Where(r => works.Contains(r.WorkId))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsValidated, false)
                .SetProperty(r => r.ArtifactJson, (string?)null)
                .SetProperty(r => r.Version, (string?)null).SetProperty(r => r.Notes, (string?)null), ct);
        await db.Set<ReleasePreviewRecord>()
            .Where(d => db.WorkReleases.Any(r => r.Id == d.ReleaseId && works.Contains(r.WorkId))).ExecuteDeleteAsync(ct);
        await db.WorkMedia.Where(m => works.Contains(m.WorkId!.Value) && m.DeletedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.DeletedAt, now), ct);
        await db.WorkBoards.Where(b => works.Contains(b.WorkId))
            .ExecuteUpdateAsync(set => set.SetProperty(b => b.Title, (string?)null), ct);
        await db.WorkPlays.Where(p => works.Contains(p.WorkId)).ExecuteDeleteAsync(ct);
        await db.WorkPlayDays.Where(d => works.Contains(d.WorkId)).ExecuteDeleteAsync(ct);
        await db.WorkDayPlayers.Where(p => works.Contains(p.WorkId)).ExecuteDeleteAsync(ct);
        await db.WorkErrors.Where(e => works.Contains(e.WorkId)).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// The workspaces that something is left of: up to <paramref name="limit"/> of their IDs, in order, after
    /// <paramref name="after"/>. One leaves the list with <see cref="EraseWorkspaceAsync"/>, and is back when a
    /// request that was under way then has added something.
    /// </summary>
    public static async Task<IReadOnlyList<string>> WorkspacesAsync(AyrportDbContext db, string? after, int limit,
        CancellationToken ct) =>
        await db.Works.Where(g => g.RetiredAt == null || db.WorkReleases.Any(r => r.WorkId == g.Id && r.IsValidated))
            .Select(g => g.WorkspaceId)
            .Union(db.ArtifactTests.Select(t => t.WorkspaceId))
            .Union(db.WorkspaceAssets.Select(a => a.WorkspaceId))
            .Union(db.Downloads.Select(u => u.WorkspaceId))
            .Union(db.WorkspaceRetention.Select(w => w.WorkspaceId))
            .Where(id => after == null || string.Compare(id, after) > 0)
            .OrderBy(id => id).Take(limit).ToListAsync(ct);

    /// <summary>
    /// Erases a workspace that Accounts says was deleted: its works, downloads and retention record. It can be done
    /// again.
    /// </summary>
    public static async Task EraseWorkspaceAsync(AyrportDbContext db, string workspaceId, DateTimeOffset now,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await WorkspaceQuotaLock.AcquireAsync(db, workspaceId, ct);
        // The cleanup sweep removes unreferenced objects, including any unfinished reservations.
        await db.WorkspaceAssets.Where(a => a.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        var works = await db.Works.Where(g => g.WorkspaceId == workspaceId).Select(g => g.Id).ToArrayAsync(ct);
        await EraseAsync(db, works, now, ct);
        await db.Set<MediaCharge>().Where(c => c.Workspace == MediaCharge.Hash(workspaceId))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Workspace, (string?)null), ct);
        await db.AiCallDays.Where(d => d.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        await db.Downloads.Where(u => u.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        await db.WorkspaceRetention.Where(w => w.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Ends what is under way: drafts, uploads, works that wait for files, the conversation, jams, shares and invitations, previews,
    /// launches, socket tickets and rooms (their presence and messages go with them).
    /// </summary>
    private static async Task EndAsync(AyrportDbContext db, Guid[] works, DateTimeOffset now, CancellationToken ct)
    {
        // Remove the retiring title's own records. Grants already accepted by other titles
        // carry independent evidence and must keep their credit and restrictions.
        await db.RemixGrants.Where(g => works.Contains(g.SourceWorkId)).ExecuteDeleteAsync(ct);
        await db.RemixCopies.Where(c => works.Contains(c.WorkId)).ExecuteDeleteAsync(ct);
        await db.Set<WorkComment>().Where(c => works.Contains(c.WorkId)).ExecuteDeleteAsync(ct);
        await db.Set<DiscussionSetting>().Where(s => works.Contains(s.WorkId)).ExecuteDeleteAsync(ct);
        await db.WorkUploads.Where(u => works.Contains(u.WorkId) &&
                (u.Status == WorkUploadStatus.Pending || u.Status == WorkUploadStatus.Processing))
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, WorkUploadStatus.Failed)
                .SetProperty(u => u.ErrorCode, PackageRejections.WorkRetired)
                .SetProperty(u => u.FinishedAt, now), ct);
        await db.WorkUploads.Where(u => works.Contains(u.WorkId) && (u.Version != null || u.ErrorFile != null))
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Version, (string?)null)
                .SetProperty(u => u.ErrorFile, (string?)null), ct);
        await db.Set<MediaJob>().Where(j => works.Contains(j.WorkId)).ExecuteDeleteAsync(ct);
        await db.PendingVersions.Where(w => works.Contains(w.WorkId)).ExecuteDeleteAsync(ct);
        await db.ProjectSources.Where(s => works.Contains(s.WorkId)).ExecuteDeleteAsync(ct);
        await db.WorkDrafts.Where(d => works.Contains(d.WorkId)).ExecuteDeleteAsync(ct);
        await db.WorkDraftFiles.Where(f => works.Contains(f.WorkId))
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.ExpiresAt, now), ct);
        // It leaves the jams it was in, with the votes for it.
        await db.JamEntries.Where(e => works.Contains(e.WorkId)).ExecuteDeleteAsync(ct);
        await db.WorkPlayGrants.Where(g => works.Contains(g.WorkId)).ExecuteDeleteAsync(ct);
        await db.WorkShareInvitations.Where(i => works.Contains(i.WorkId)).ExecuteDeleteAsync(ct);
        // The slots stay: progress is keyed by them.
        var slots = db.Previews.Where(t => works.Contains(t.WorkId));
        var revisions = db.PreviewRevisions.Where(r => slots.Select(t => t.Id).Contains(r.PreviewId));
        await slots.Where(t => t.RetiredAt == null).ExecuteUpdateAsync(set => set
            .SetProperty(t => t.ActiveRevisionId, (Guid?)null).SetProperty(t => t.RetiredAt, now), ct);
        await revisions.ExecuteDeleteAsync(ct);
        await db.ArtifactTests.Where(t => works.Contains(t.WorkId)).ExecuteDeleteAsync(ct);
        await db.WorkLaunches.Where(l => works.Contains(l.WorkId)).ExecuteDeleteAsync(ct);
        await db.WorkSocketTickets.Where(t => works.Contains(t.WorkId)).ExecuteDeleteAsync(ct);
        await db.WorkRooms.Where(r => works.Contains(r.WorkId)).ExecuteDeleteAsync(ct);
    }
}

/// <summary>A publisher's deletion of one work (<see cref="IWorkRetirement"/>), in a transaction of its own.</summary>
public sealed class WorkRetirement(AyrportDbContext db) : IWorkRetirement
{
    public async Task<bool> RetireAsync(Guid workId, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Of two deletions at once, one waits here for the other and then finds it done.
        if (await db.Works.Where(g => g.Id == workId && g.RetiredAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.RetiredAt, now), ct) == 0)
            return false;
        await WorkTakedown.EraseAsync(db, [workId], now, ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
