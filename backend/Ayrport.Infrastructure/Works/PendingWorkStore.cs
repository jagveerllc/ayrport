using System.Text.Json;
using Ayrport.Application.Works;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Works;

/// <summary>Works whose files are on their way or being checked (<see cref="IPendingWorkStore"/>).</summary>
public sealed class PendingWorkStore(AyrportDbContext db) : IPendingWorkStore
{
    public async Task<bool> TryAddAsync(PendingWork work, string linkHash, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Include reserved places (waiting for files) in the workspace bound. Completing
        // many links at once must not bypass the cap. A new link replaces this title's old one.
        await WorkspaceQuotaLock.AcquireAsync(db, work.WorkspaceId, ct);
        // Serialize the replacement with the last file being attached. If that file
        // wins, its row now counts as Checking. A refusal rolls back both writes.
        var waiting = await db.PendingWorks.FromSql($"""
            SELECT * FROM "PendingWorks" WHERE "GameId" = {work.GameId} AND "State" = 'Waiting' ORDER BY "Id" FOR UPDATE
            """).AsNoTracking().ToListAsync(ct);
        var replaced = waiting.Where(w => Read(w.PlanJson).Artwork == work.Plan.Artwork).Select(w => w.Id).ToArray();
        await db.PendingWorks.Where(w => replaced.Contains(w.Id)).ExecuteDeleteAsync(ct);
        var workspace = db.PendingWorks.Where(w => db.Games.Any(g => g.Id == w.GameId && g.WorkspaceId == work.WorkspaceId));
        await workspace.Where(w => w.State == PendingWorkState.Waiting && w.LinkEndsAt <= now)
            .ExecuteUpdateAsync(set => set.SetProperty(w => w.State, PendingWorkState.Failed)
                .SetProperty(w => w.Problem, "upload-link-expired"), ct);
        var reserved = workspace.Where(w => w.State == PendingWorkState.Checking || w.State == PendingWorkState.Waiting);
        if (await reserved.CountAsync(w => w.GameId == work.GameId, ct) >= 4 || await reserved.CountAsync(ct) >= 32)
            return false;
        db.PendingWorks.Add(new PendingWorkRecord
        {
            Id = work.Id, GameId = work.GameId, Subject = work.Subject, State = work.State,
            PlanJson = Write(work.Plan), LinkHash = linkHash, LinkEndsAt = work.LinkEndsAt, CreatedAt = now,
            ExpiresAt = now + WorkLinks.Kept
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public Task<PendingWork?> FindAsync(Guid id, CancellationToken ct = default) =>
        ReadAsync(db.PendingWorks.Where(w => w.Id == id), ct);

    public Task<PendingWork?> FindByLinkAsync(string linkHash, DateTimeOffset now, CancellationToken ct = default) =>
        ReadAsync(db.PendingWorks.Where(w => w.LinkHash == linkHash && w.LinkEndsAt > now), ct);

    public Task<PendingWork?> LockAsync(Guid id, CancellationToken ct = default) =>
        ReadAsync(db.PendingWorks.FromSql($"""SELECT * FROM "PendingWorks" WHERE "Id" = {id} FOR UPDATE"""), ct);

    public Task UpdateAsync(PendingWork work, CancellationToken ct = default)
    {
        var plan = Write(work.Plan);
        return db.PendingWorks.Where(w => w.Id == work.Id).ExecuteUpdateAsync(set => set.SetProperty(w => w.PlanJson, plan)
            .SetProperty(w => w.State, work.State).SetProperty(w => w.Problem, work.Problem), ct);
    }

    public Task RemoveAsync(Guid id, CancellationToken ct = default) =>
        db.PendingWorks.Where(w => w.Id == id).ExecuteDeleteAsync(ct);

    public async Task<IReadOnlyList<PendingWorkCursor>> CheckingAsync(PendingWorkCursor? after, int limit, CancellationToken ct = default)
    {
        var rows = db.PendingWorks.Where(w => w.State == PendingWorkState.Checking);
        if (after != null)
            rows = rows.Where(w => w.CreatedAt > after.CreatedAt ||
                w.CreatedAt == after.CreatedAt && w.Id.CompareTo(after.Id) > 0);
        return await rows.OrderBy(w => w.CreatedAt).ThenBy(w => w.Id).Take(limit)
            .Select(w => new PendingWorkCursor(w.CreatedAt, w.Id)).ToListAsync(ct);
    }

    public async Task<WorkFilesState> FilesStateAsync(PendingWork work, CancellationToken ct = default)
    {
        Guid?[] pictures = Ids(work, WorkFileKinds.Picture), recordings = Ids(work, WorkFileKinds.Recording);
        var states = pictures.Length == 0 ? [] : await db.GameMedia.Where(m => m.GameId == work.GameId &&
                m.DeletedAt == null && pictures.Contains(m.Id))
            .Select(m => m.Status == GameMediaStatus.Ready ? WorkFilesState.Ready
                : m.Status == GameMediaStatus.Failed ? WorkFilesState.Failed : WorkFilesState.Checking).ToListAsync(ct);
        if (recordings.Length > 0)
            states.AddRange(await db.AudioAssets.Where(a => a.GameId == work.GameId && recordings.Contains(a.Id))
                .Select(a => a.Status == "Ready" ? WorkFilesState.Ready
                    : a.Status == "Failed" || a.Status == "Deleting" ? WorkFilesState.Failed : WorkFilesState.Checking)
                .ToListAsync(ct));
        // One that an editor deleted meanwhile can't come any more.
        if (states.Count < pictures.Length + recordings.Length || states.Contains(WorkFilesState.Failed))
            return WorkFilesState.Failed;
        return states.Contains(WorkFilesState.Checking) ? WorkFilesState.Checking : WorkFilesState.Ready;
    }

    public Task<bool> IsReleasedAsync(Guid gameId, Guid id, CancellationToken ct = default) =>
        db.GameReleases.AnyAsync(r => r.Id == id && r.GameId == gameId && r.IsValidated, ct);

    private static Guid?[] Ids(PendingWork work, string kind) =>
        [.. work.Plan.Files.Where(file => file.Kind == kind).Select(file => file.Id)];

    private async Task<PendingWork?> ReadAsync(IQueryable<PendingWorkRecord> works, CancellationToken ct)
    {
        if (await works.AsNoTracking().SingleOrDefaultAsync(ct) is not { } work ||
            await db.Games.AsNoTracking().Where(g => g.Id == work.GameId && g.RetiredAt == null)
                .Select(g => new { g.WorkspaceId, g.Kind, g.Title }).SingleOrDefaultAsync(ct) is not { } game) return null;
        return new(work.Id, work.GameId, game.WorkspaceId, game.Kind, game.Title, work.Subject, work.State,
            Read(work.PlanJson), work.Problem, work.LinkEndsAt);
    }

    private static WorkPlan Read(string plan) => JsonSerializer.Deserialize<WorkPlan>(plan, JsonSerializerOptions.Web)!;

    private static string Write(WorkPlan plan) => JsonSerializer.Serialize(plan, JsonSerializerOptions.Web);
}
