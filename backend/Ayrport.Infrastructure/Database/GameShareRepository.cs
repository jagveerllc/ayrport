using System.Data;
using Ayrport.Application.Sharing;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// People shares and share invitations in PostgreSQL. A change locks the game's row
/// (<c>SELECT … FOR UPDATE</c>) first, so changes to one game's shares run one at a time.
/// </summary>
public sealed class GameShareRepository(AyrportDbContext db) : IGameShareRepository
{
    public async Task<IReadOnlyList<PersonGrant>> ListGrantsAsync(Guid gameId, CancellationToken ct = default) =>
        (await db.GamePlayGrants.AsNoTracking().Where(g => g.GameId == gameId).ToListAsync(ct))
        .Select(ToGrant).ToList();

    public async Task<IReadOnlyList<ShareInvitation>> ListOpenAsync(Guid gameId, DateTimeOffset now,
        CancellationToken ct = default) =>
        (await db.GameShareInvitations.AsNoTracking()
            .Where(i => i.GameId == gameId && i.Status == InvitationStatus.Pending && (i.ExpiresAt > now || i.AskedAt != null))
            .OrderBy(i => i.CreatedAt).ToListAsync(ct))
        .Select(ToInvitation).ToList();

    public async Task<ShareInvitation?> FindInvitationAsync(Guid invitationId, CancellationToken ct = default) =>
        await db.GameShareInvitations.AsNoTracking().SingleOrDefaultAsync(i => i.Id == invitationId, ct) is { } row
            ? ToInvitation(row)
            : null;

    public Task DeleteGrantAsync(Guid gameId, Guid shareId, CancellationToken ct = default) =>
        db.GamePlayGrants.Where(g => g.GameId == gameId && g.Id == shareId).ExecuteDeleteAsync(ct);

    public async Task<IReadOnlyList<AddressedShareInvitation>> ListAddressedToAsync(string email,
        DateTimeOffset endAfter, CancellationToken ct = default)
    {
        var rows = await (from invitation in db.GameShareInvitations.AsNoTracking()
                join game in db.Games.AsNoTracking() on invitation.GameId equals game.Id
                where invitation.Email == email && invitation.Status == InvitationStatus.Pending &&
                      invitation.ExpiresAt > endAfter && game.RetiredAt == null
                orderby invitation.CreatedAt
                select new { invitation, Title = game.LiveTitle, game.Kind })
            .Take(ShareLimits.MaxActive).ToListAsync(ct);
        return rows.Select(r => new AddressedShareInvitation(ToInvitation(r.invitation), r.Title, r.Kind)).ToList();
    }

    public async Task<IReadOnlyList<SharedTitleView>> ListSharedWithAsync(string subject, DateTimeOffset now,
        CancellationToken ct = default) =>
        await (from grant in db.GamePlayGrants.AsNoTracking()
                join game in db.Games.AsNoTracking() on grant.GameId equals game.Id
                where grant.Subject == subject && (grant.ExpiresAt == null || grant.ExpiresAt > now) &&
                      game.RetiredAt == null && game.IsPublished && game.HiddenAt == null &&
                      (game.Audience == GameAudience.People || game.Audience == GameAudience.Unlisted ||
                       game.Audience == GameAudience.Public)
                orderby game.LiveTitle, game.Id
                select new SharedTitleView(game.Id, game.LiveTitle, game.Kind,
                    db.GameShareInvitations
                        .Where(i => i.GameId == game.Id && i.RespondedBySubject == subject &&
                                    i.Status == InvitationStatus.Accepted)
                        .OrderByDescending(i => i.RespondedAt).Select(i => i.InvitedByName).FirstOrDefault(),
                    grant.ExpiresAt))
            .Take(ShareLimits.MaxActive).ToListAsync(ct);

    public async Task<IGameShareChange?> LockAsync(Guid gameId, CancellationToken ct = default)
    {
        var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            // Games carry an xmin concurrency token, which SELECT * leaves out, so it is named.
            var game = await db.Games
                .FromSqlInterpolated($"SELECT *, xmin FROM \"Games\" WHERE \"Id\" = {gameId} FOR UPDATE")
                .AsNoTracking().SingleOrDefaultAsync(ct);
            if (game is null || game.RetiredAt is not null)
            {
                await transaction.DisposeAsync();
                return null;
            }
            return new ShareChange(db, transaction, gameId, game.LiveTitle, game.Kind);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private static PersonGrant ToGrant(GamePlayGrantRecord g) => new(g.Id, g.GameId, g.Subject, g.Email, g.ExpiresAt);

    private static ShareInvitation ToInvitation(GameShareInvitationRecord i) =>
        new(i.Id, i.GameId, i.Email, i.Status, i.TokenHash, i.AccessExpiresAt, i.InvitedBySubject, i.InvitedByName,
            i.CreatedAt, i.ExpiresAt, i.RespondedAt, i.AskedAt);

    private sealed class ShareChange(AyrportDbContext db, IDbContextTransaction transaction, Guid gameId, string title,
        string kind) : IGameShareChange
    {
        public string Title => title;
        public string Kind => kind;
        private bool committed;

        public async Task<int> CountActiveAsync(DateTimeOffset now, CancellationToken ct = default) =>
            await db.GamePlayGrants.CountAsync(g => g.GameId == gameId && (g.ExpiresAt == null || g.ExpiresAt > now),
                ct) +
            await db.GameShareInvitations.CountAsync(i => i.GameId == gameId &&
                i.Status == InvitationStatus.Pending && i.ExpiresAt > now, ct);

        public async Task<PersonGrant?> GrantAsync(string subject, CancellationToken ct = default) =>
            await db.GamePlayGrants.SingleOrDefaultAsync(g => g.GameId == gameId && g.Subject == subject, ct)
                is { } row ? ToGrant(row) : null;

        public async Task<ShareInvitation?> InvitationAsync(Guid invitationId, CancellationToken ct = default) =>
            await db.GameShareInvitations.SingleOrDefaultAsync(i => i.Id == invitationId && i.GameId == gameId, ct)
                is { } row ? ToInvitation(row) : null;

        public async Task<IReadOnlyList<ShareInvitation>> PendingForAsync(string email,
            CancellationToken ct = default) =>
            (await db.GameShareInvitations.Where(i => i.GameId == gameId && i.Email == email &&
                i.Status == InvitationStatus.Pending).ToListAsync(ct)).Select(ToInvitation).ToList();

        public async Task<PersonGrant> UpsertGrantAsync(string subject, string email, DateTimeOffset? expiresAt,
            CancellationToken ct = default)
        {
            var row = await db.GamePlayGrants.SingleOrDefaultAsync(g => g.GameId == gameId && g.Subject == subject,
                ct);
            if (row is null)
            {
                row = new GamePlayGrantRecord
                {
                    Id = Guid.NewGuid(), GameId = gameId, Subject = subject, Email = email, ExpiresAt = expiresAt
                };
                db.GamePlayGrants.Add(row);
            }
            else
            {
                row.Email = email;
                row.ExpiresAt = expiresAt;
            }
            return ToGrant(row);
        }

        public void AddInvitation(ShareInvitation invitation) => db.GameShareInvitations.Add(
            new GameShareInvitationRecord
            {
                Id = invitation.Id, GameId = gameId, Email = invitation.Email, Status = invitation.Status,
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

        private GameShareInvitationRecord Tracked(Guid invitationId) =>
            db.GameShareInvitations.Local.Single(i => i.Id == invitationId);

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
