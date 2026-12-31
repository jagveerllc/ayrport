using System.Data;
using Ayrport.Application.Sharing;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// People shares and share invitations in PostgreSQL. A change locks the work's row
/// (<c>SELECT … FOR UPDATE</c>) first, so changes to one work's shares run one at a time.
/// </summary>
public sealed class WorkShareRepository(AyrportDbContext db) : IWorkShareRepository
{
    public async Task<IReadOnlyList<PersonGrant>> ListGrantsAsync(Guid workId, CancellationToken ct = default) =>
        (await db.WorkPlayGrants.AsNoTracking().Where(g => g.WorkId == workId).ToListAsync(ct))
        .Select(ToGrant).ToList();

    public async Task<IReadOnlyList<ShareInvitation>> ListOpenAsync(Guid workId, DateTimeOffset now,
        CancellationToken ct = default) =>
        (await db.WorkShareInvitations.AsNoTracking()
            .Where(i => i.WorkId == workId && i.Status == InvitationStatus.Pending && (i.ExpiresAt > now || i.AskedAt != null))
            .OrderBy(i => i.CreatedAt).ToListAsync(ct))
        .Select(ToInvitation).ToList();

    public async Task<ShareInvitation?> FindInvitationAsync(Guid invitationId, CancellationToken ct = default) =>
        await db.WorkShareInvitations.AsNoTracking().SingleOrDefaultAsync(i => i.Id == invitationId, ct) is { } row
            ? ToInvitation(row)
            : null;

    public Task DeleteGrantAsync(Guid workId, Guid shareId, CancellationToken ct = default) =>
        db.WorkPlayGrants.Where(g => g.WorkId == workId && g.Id == shareId).ExecuteDeleteAsync(ct);

    public async Task<IReadOnlyList<AddressedShareInvitation>> ListAddressedToAsync(string email,
        DateTimeOffset endAfter, CancellationToken ct = default)
    {
        var rows = await (from invitation in db.WorkShareInvitations.AsNoTracking()
                join work in db.Works.AsNoTracking() on invitation.WorkId equals work.Id
                where invitation.Email == email && invitation.Status == InvitationStatus.Pending &&
                      invitation.ExpiresAt > endAfter && work.RetiredAt == null
                orderby invitation.CreatedAt
                select new { invitation, work.Title, work.Language })
            .Take(ShareLimits.MaxActive).ToListAsync(ct);
        return rows.Select(r => new AddressedShareInvitation(ToInvitation(r.invitation), r.Title, r.Language)).ToList();
    }

    public async Task<IReadOnlyList<SharedTitleView>> ListSharedWithAsync(string subject, DateTimeOffset now,
        CancellationToken ct = default) =>
        await (from grant in db.WorkPlayGrants.AsNoTracking()
                join work in db.Works.AsNoTracking() on grant.WorkId equals work.Id
                where grant.Subject == subject && (grant.ExpiresAt == null || grant.ExpiresAt > now) &&
                      work.RetiredAt == null && work.IsPublished && work.HiddenAt == null &&
                      (work.Audience == WorkAudience.People || work.Audience == WorkAudience.Unlisted ||
                       work.Audience == WorkAudience.Public)
                orderby work.Title, work.Id
                select new SharedTitleView(work.Id, work.Title, work.Language,
                    db.WorkShareInvitations
                        .Where(i => i.WorkId == work.Id && i.RespondedBySubject == subject &&
                                    i.Status == InvitationStatus.Accepted)
                        .OrderByDescending(i => i.RespondedAt).Select(i => i.InvitedByName).FirstOrDefault(),
                    grant.ExpiresAt))
            .Take(ShareLimits.MaxActive).ToListAsync(ct);

    public async Task<IWorkShareChange?> LockAsync(Guid workId, CancellationToken ct = default)
    {
        var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            // Works carry an xmin concurrency token, which SELECT * leaves out, so it is named.
            var work = await db.Works
                .FromSqlInterpolated($"SELECT *, xmin FROM \"Works\" WHERE \"Id\" = {workId} FOR UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(ct);
            if (work is null || work.RetiredAt is not null)
            {
                await transaction.DisposeAsync();
                return null;
            }
            return new ShareChange(db, transaction, workId, work.Title);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private static PersonGrant ToGrant(WorkPlayGrantRecord g) => new(g.Id, g.WorkId, g.Subject, g.Email, g.ExpiresAt);

    private static ShareInvitation ToInvitation(WorkShareInvitationRecord i) =>
        new(i.Id, i.WorkId, i.Email, i.Status, i.TokenHash, i.AccessExpiresAt, i.InvitedBySubject, i.InvitedByName,
            i.CreatedAt, i.ExpiresAt, i.RespondedAt, i.AskedAt);

    private sealed class ShareChange(AyrportDbContext db, IDbContextTransaction transaction, Guid workId, string title) : IWorkShareChange
    {
        public string Title => title;
        private bool committed;

        public async Task<int> CountActiveAsync(DateTimeOffset now, CancellationToken ct = default) =>
            await db.WorkPlayGrants.CountAsync(g => g.WorkId == workId && (g.ExpiresAt == null || g.ExpiresAt > now),
                ct) +
            await db.WorkShareInvitations.CountAsync(i => i.WorkId == workId &&
                i.Status == InvitationStatus.Pending && i.ExpiresAt > now, ct);

        public async Task<PersonGrant?> GrantAsync(string subject, CancellationToken ct = default) =>
            await db.WorkPlayGrants.SingleOrDefaultAsync(g => g.WorkId == workId && g.Subject == subject, ct)
                is { } row ? ToGrant(row) : null;

        public async Task<ShareInvitation?> InvitationAsync(Guid invitationId, CancellationToken ct = default) =>
            await db.WorkShareInvitations.SingleOrDefaultAsync(i => i.Id == invitationId && i.WorkId == workId, ct)
                is { } row ? ToInvitation(row) : null;

        public async Task<IReadOnlyList<ShareInvitation>> PendingForAsync(string email,
            CancellationToken ct = default) =>
            (await db.WorkShareInvitations.Where(i => i.WorkId == workId && i.Email == email &&
                i.Status == InvitationStatus.Pending).ToListAsync(ct)).Select(ToInvitation).ToList();

        public async Task<PersonGrant> UpsertGrantAsync(string subject, string email, DateTimeOffset? expiresAt,
            CancellationToken ct = default)
        {
            var row = await db.WorkPlayGrants.SingleOrDefaultAsync(g => g.WorkId == workId && g.Subject == subject,
                ct);
            if (row is null)
            {
                row = new WorkPlayGrantRecord
                {
                    Id = Guid.NewGuid(), WorkId = workId, Subject = subject, Email = email, ExpiresAt = expiresAt
                };
                db.WorkPlayGrants.Add(row);
            }
            else
            {
                row.Email = email;
                row.ExpiresAt = expiresAt;
            }
            return ToGrant(row);
        }

        public void AddInvitation(ShareInvitation invitation) => db.WorkShareInvitations.Add(
            new WorkShareInvitationRecord
            {
                Id = invitation.Id, WorkId = workId, Email = invitation.Email, Status = invitation.Status,
                TokenHash = invitation.TokenHash, AccessExpiresAt = invitation.AccessExpiresAt,
                InvitedBySubject = invitation.InvitedBySubject, InvitedByName = invitation.InvitedByName,
                CreatedAt = invitation.CreatedAt, ExpiresAt = invitation.ExpiresAt
            });

        public void SetInvitationStatus(Guid invitationId, InvitationStatus status, DateTimeOffset at,
            string? respondedBy)
        {
            var row = Tracked(invitationId);
            row.Status = status;
            row.RespondedAt = at;
            row.RespondedBySubject = respondedBy;
        }

        public void AskAgain(Guid invitationId, DateTimeOffset at) => Tracked(invitationId).AskedAt = at;

        public void Renew(Guid invitationId, DateTimeOffset expiresAt)
        {
            var row = Tracked(invitationId);
            row.ExpiresAt = expiresAt;
            row.AskedAt = null;
        }

        private WorkShareInvitationRecord Tracked(Guid invitationId) =>
            db.WorkShareInvitations.Local.Single(i => i.Id == invitationId);

        public Task FlushAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);

        public async Task CommitAsync(CancellationToken ct = default)
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            committed = true;
        }

        public async ValueTask DisposeAsync()
        {
            if (!committed)
                db.ChangeTracker.Clear();
            await transaction.DisposeAsync();
        }
    }
}
