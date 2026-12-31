using Ayrport.Application.Players;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.Accounts;

namespace Ayrport.Api.Storage;

/// <summary>
/// Erases what Ayrport keeps about a person who deleted their account. Their Personal workspace goes the same way as a
/// Team (<see cref="WorkspaceEraser"/>).
/// </summary>
internal sealed class AccountEraser(IPlayerDataEraser player) : IAccountEraser
{
    public Task EraseAsync(string sub, CancellationToken ct) =>
        player.EraseAsync(new PlayerDataScope(sub, VerifiedEmail: null, AccountDeleted: true), ct);
}

/// <summary>
/// Erases the titles, keys and records of a workspace that was deleted in Accounts: a Team, or the Personal workspace of
/// a deleted account, because Ayrport doesn't record whose a workspace is. The shared worker calls it only for a workspace
/// that Accounts knows and says is deleted. Nothing has to be closed first: every request asks Accounts who is in one.
/// </summary>
internal sealed class WorkspaceEraser(AyrportDbContext db, TimeProvider clock) : ITeamEraser
{
    public Task<IReadOnlyList<string>> ListAsync(string? after, int limit, CancellationToken ct) =>
        WorkTakedown.WorkspacesAsync(db, after, limit, ct);

    public Task EraseAsync(string workspaceId, long? revision, CancellationToken ct) =>
        WorkTakedown.EraseWorkspaceAsync(db, workspaceId, clock.GetUtcNow(), ct);
}
