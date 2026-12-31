using System.Data;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Ayrport.Application.Players;
using Ayrport.Application.Sharing;
using Ayrport.Domain.Access;
using Jagveer.Platform.Runtime.Keys;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Deletes one person's Ayrport data in a single READ COMMITTED transaction
/// (<see cref="DeletePlayerDataCommand"/>). Work rooms are changed under the same advisory lock the work services take.
/// </summary>
public sealed class PlayerDataEraser(AyrportDbContext db) : IPlayerDataEraser
{
    public async Task<PlayerDataDeletion> EraseAsync(PlayerDataScope scope, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            var deleted = await ErasePlayerAsync(scope, await AddressesAsync(scope, ct), ct);
            // Clearing player data must not reset a creator's daily budget or concurrent requests.
            if (scope.AccountDeleted)
            {
                await db.Set<MediaCharge>().Where(c => c.Person == MediaCharge.Hash(scope.Subject))
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.Person, (string?)null), ct);
                await RemixGrant.LockGrantorAsync(db, scope.Subject, ct);
                await db.RemixGrants.Where(g => g.Grantor == scope.Subject)
                    .ExecuteUpdateAsync(s => s.SetProperty(g => g.WithdrawnAt, g => g.WithdrawnAt ?? DateTimeOffset.UtcNow)
                        .SetProperty(g => g.Grantor, "").SetProperty(g => g.Credit, ""), ct);
            }
            await transaction.CommitAsync(ct);
            return deleted;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// The addresses Ayrport has seen verified as the person's: the one they confirm with (the account-deletion feed
    /// carries none), and those recorded with their people shares and the invitations they accepted or declined (which
    /// needed that address verified). Invitations to any of them are addressed to them.
    /// </summary>
    private async Task<string[]> AddressesAsync(PlayerDataScope scope, CancellationToken ct)
    {
        var subject = scope.Subject;
        var addresses = new HashSet<string>(StringComparer.Ordinal);
        if (scope.VerifiedEmail is { } email)
            addresses.Add(email);
        addresses.UnionWith(await db.WorkPlayGrants.Where(g => g.Subject == subject)
            .Select(g => g.Email).ToListAsync(ct));
        addresses.UnionWith(await db.WorkShareInvitations
            .Where(i => i.RespondedBySubject == subject &&
                        (i.Status == InvitationStatus.Accepted || i.Status == InvitationStatus.Declined))
            .Select(i => i.Email).ToListAsync(ct));
        return addresses.Order(StringComparer.Ordinal).ToArray();
    }

    private async Task<PlayerDataDeletion> ErasePlayerAsync(PlayerDataScope scope, string[] addresses,
        CancellationToken ct)
    {
        var subject = scope.Subject;

        await db.Set<ExhibitionRecord>().Where(x => x.Owner == subject).ExecuteDeleteAsync(ct);
        // The cleanup worker takes the files of their covers away, and then these rows.
        await db.WorkMedia.Where(m => m.CollectionId != null && m.CreatedBySubject == subject && m.DeletedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.DeletedAt, m => DateTimeOffset.UtcNow), ct);
        await db.Set<SavedCollectionRecord>().Where(x => x.Owner == subject).ExecuteDeleteAsync(ct);
        await db.Set<BookmarkRecord>().Where(x => x.Owner == subject).ExecuteDeleteAsync(ct);
        await db.WorkSaveMutations.Where(m => m.Subject == subject).ExecuteDeleteAsync(ct);
        var saves = await db.WorkSaves.Where(s => s.Subject == subject).ExecuteDeleteAsync(ct);
        var preferences = await db.WorkPreferences.Where(p => p.Subject == subject).ExecuteDeleteAsync(ct);
        var scores = await db.WorkScores.Where(s => s.Subject == subject).ExecuteDeleteAsync(ct);
        var grants = await db.WorkPlayGrants.Where(g => g.Subject == subject).ExecuteDeleteAsync(ct);
        await DiscussionModel.ErasePlayerAsync(db, subject, ct);
        await db.PreviewCompletions.Where(c => c.Subject == subject).ExecuteDeleteAsync(ct);
        await db.SeenCards.Where(c => c.Subject == subject).ExecuteDeleteAsync(ct);
        await db.PreviewLaunches.Where(l => l.Subject == subject).ExecuteDeleteAsync(ct);
        await db.ArtifactTests.Where(t => t.Subject == subject).ExecuteDeleteAsync(ct);
        var launches = await db.WorkLaunches.Where(l => l.Subject == subject).ExecuteDeleteAsync(ct);
        await db.WorkSocketTickets.Where(t => t.Subject == subject).ExecuteDeleteAsync(ct);
        // What they asked an assistant to add, while files are missing or being checked.
        await db.PendingVersions.Where(w => w.Subject == subject).ExecuteDeleteAsync(ct);
        await db.Set<MediaJob>().Where(j => j.Subject == subject).ExecuteDeleteAsync(ct);
        // Their "Recently played", and their place in the works' daily player counts (the counts stay).
        var playHistory = await db.PlayerRecentWorks.Where(r => r.Subject == subject).ExecuteDeleteAsync(ct);
        var subjectHash = PlayStatsStore.SubjectHash(subject);
        await db.WorkDayPlayers.Where(p => p.SubjectHash == subjectHash).ExecuteDeleteAsync(ct);
        var achievements = await db.WorkAchievementUnlocks.Where(u => u.SubjectHash == subjectHash)
            .ExecuteDeleteAsync(ct);
        var apiKeys = await db.Set<ApiKey>().Where(k => k.Subject == subject).ExecuteDeleteAsync(ct);
        await db.NamedPlayers.Where(n => n.Subject == subject).ExecuteDeleteAsync(ct);
        await db.NotificationStates.Where(n => n.Subject == subject).ExecuteDeleteAsync(ct);
        await db.NotificationReads.Where(n => n.Subject == subject).ExecuteDeleteAsync(ct);
        await db.JamVotes.Where(v => v.Subject == subject).ExecuteDeleteAsync(ct);
        // Their likes, and with them their part of every work's count.
        var likes = await db.WorkLikes.Where(l => l.Subject == subject).ExecuteDeleteAsync(ct);

        // Invitations addressed to them (by an address verified as theirs, or answered by them) go; invitations they
        // sent stay for their works, without their name.
        var invitations = await db.WorkShareInvitations.Where(i =>
                addresses.Contains(i.Email) ||
                (i.Status == InvitationStatus.Accepted || i.Status == InvitationStatus.Declined) &&
                i.RespondedBySubject == subject)
            .ExecuteDeleteAsync(ct);
        await db.WorkShareInvitations.Where(i => i.InvitedBySubject == subject && i.InvitedByName != null)
            .ExecuteUpdateAsync(set => set.SetProperty(i => i.InvitedByName, (string?)null), ct);

        var rooms = await LeaveRoomsAsync(subject, ct);
        return new PlayerDataDeletion(saves, preferences, scores, rooms, grants, invitations, launches,
            playHistory, apiKeys, likes, achievements);
    }

    /// <summary>
    /// Removes the person from every work room: their presence and the messages they sent. Message data is whatever
    /// the work put there (it may be chat), so it is deleted rather than left under an anonymous id. A room they
    /// created stays for the other players, with no creator. Rooms live two hours at most.
    /// </summary>
    private async Task<int> LeaveRoomsAsync(string subject, CancellationToken ct)
    {
        // The player id in a message is the work's pseudonym for them (WorkPlayerIds), computed here per room.
        var candidates = await db.Database.SqlQuery<Guid>($"""
            SELECT r."Id" AS "Value" FROM "WorkRooms" r
            WHERE r."Creator" = {subject}
               OR EXISTS (SELECT 1 FROM "WorkRoomPlayers" p WHERE p."RoomId" = r."Id" AND p."Subject" = {subject})
               OR EXISTS (SELECT 1 FROM "WorkRoomMessages" m WHERE m."RoomId" = r."Id"
                          AND m."PlayerId" = left(encode(sha256(convert_to(
                              replace(r."WorkId"::text, '-', '') || ':' || {subject}::text, 'UTF8')), 'hex'), 32))
            ORDER BY r."Id"
            """).ToListAsync(ct);
        var changed = 0;
        foreach (var roomId in candidates)
        {
            // The work services' lock for this room (WorkRoomStore), so no concurrent join brings them back.
            var key = $"room:{roomId}";
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))",
                ct);
            var room = await db.WorkRooms.SingleOrDefaultAsync(r => r.Id == roomId, ct);
            if (room is null)
                continue;
            var playerId = WorkPlayerIds.For(room.WorkId, subject);
            await db.WorkRoomPlayers.Where(p => p.RoomId == roomId && p.Subject == subject).ExecuteDeleteAsync(ct);
            await db.WorkRoomMessages.Where(m => m.RoomId == roomId && m.PlayerId == playerId).ExecuteDeleteAsync(ct);
            if (room.Creator == subject)
                room.Creator = "";
            changed++;
        }
        await db.SaveChangesAsync(ct);
        return changed;
    }
}
