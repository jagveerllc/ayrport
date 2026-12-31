using System.Text.Json;
using Ayrport.Application.Works;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Works;

/// <summary>Works whose files are on their way or being checked (<see cref="IPendingVersionStore"/>).</summary>
public sealed class PendingVersionStore(AyrportDbContext db) : IPendingVersionStore
{
    public async Task<bool> TryAddAsync(PendingVersion version, string linkHash, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Include reserved places (waiting for files) in the workspace bound. Completing
        // many links at once must not bypass the cap. A new link replaces this title's old one.
        await WorkspaceQuotaLock.AcquireAsync(db, version.WorkspaceId, ct);
        // Serialize the replacement with the last file being attached. If that file
        // wins, its row stays. A refusal rolls back both writes.
        var waiting = await db.PendingVersions.FromSql($"""
            SELECT * FROM "PendingVersions" WHERE "WorkId" = {version.WorkId} AND "State" = 'Waiting' ORDER BY "Id" FOR UPDATE
            """).AsNoTracking().ToListAsync(ct);
        var replaced = waiting.Where(w => Read(w.PlanJson).Artwork == version.Plan.Artwork).Select(w => w.Id).ToArray();
        await db.PendingVersions.Where(w => replaced.Contains(w.Id)).ExecuteDeleteAsync(ct);
        var workspace = db.PendingVersions.Where(w => db.Works.Any(g => g.Id == w.WorkId && g.WorkspaceId == version.WorkspaceId));
        await workspace.Where(w => w.State == PendingVersionState.Waiting && w.LinkEndsAt <= now)
            .ExecuteUpdateAsync(set => set.SetProperty(w => w.State, PendingVersionState.Failed)
                .SetProperty(w => w.Problem, "upload-link-expired"), ct);
        var reserved = workspace.Where(w => w.State == PendingVersionState.Waiting);
        if (await reserved.CountAsync(w => w.WorkId == version.WorkId, ct) >= 4 || await reserved.CountAsync(ct) >= 32)
            return false;
        db.PendingVersions.Add(new PendingVersionRecord
        {
            Id = version.Id, WorkId = version.WorkId, Subject = version.Subject, State = version.State,
            PlanJson = Write(version.Plan), LinkHash = linkHash, LinkEndsAt = version.LinkEndsAt, CreatedAt = now,
            ExpiresAt = now + VersionLinks.Kept
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public Task<PendingVersion?> FindAsync(Guid id, CancellationToken ct = default) =>
        ReadAsync(db.PendingVersions.Where(w => w.Id == id), ct);

    public Task<PendingVersion?> FindByLinkAsync(string linkHash, DateTimeOffset now, CancellationToken ct = default) =>
        ReadAsync(db.PendingVersions.Where(w => w.LinkHash == linkHash && w.LinkEndsAt > now), ct);

    public Task<PendingVersion?> LockAsync(Guid id, CancellationToken ct = default) =>
        ReadAsync(db.PendingVersions.FromSql($"""SELECT * FROM "PendingVersions" WHERE "Id" = {id} FOR UPDATE"""), ct);

    public Task UpdateAsync(PendingVersion version, CancellationToken ct = default)
    {
        var plan = Write(version.Plan);
        return db.PendingVersions.Where(w => w.Id == version.Id).ExecuteUpdateAsync(set => set.SetProperty(w => w.PlanJson, plan)
            .SetProperty(w => w.State, version.State).SetProperty(w => w.Problem, version.Problem), ct);
    }

    public Task RemoveAsync(Guid id, CancellationToken ct = default) =>
        db.PendingVersions.Where(w => w.Id == id).ExecuteDeleteAsync(ct);

    public async Task<VersionFilesState> FilesStateAsync(PendingVersion version, CancellationToken ct = default)
    {
        Guid?[] pictures = Ids(version, VersionFileKinds.Picture);
        var states = pictures.Length == 0 ? [] : await db.WorkMedia.Where(m => m.WorkId == version.WorkId &&
                m.DeletedAt == null && pictures.Contains(m.Id))
            .Select(m => m.Status == WorkMediaStatus.Ready ? VersionFilesState.Ready
                : m.Status == WorkMediaStatus.Failed ? VersionFilesState.Failed : VersionFilesState.Checking).ToListAsync(ct);
        // One that an editor deleted meanwhile can't come any more.
        if (states.Count < pictures.Length || states.Contains(VersionFilesState.Failed))
            return VersionFilesState.Failed;
        return states.Contains(VersionFilesState.Checking) ? VersionFilesState.Checking : VersionFilesState.Ready;
    }

    public Task<bool> IsReleasedAsync(Guid workId, Guid id, CancellationToken ct = default) =>
        db.WorkReleases.AnyAsync(r => r.Id == id && r.WorkId == workId && r.IsValidated, ct);

    private static Guid?[] Ids(PendingVersion version, string kind) =>
        [.. version.Plan.Files.Where(file => file.Kind == kind).Select(file => file.Id)];

    private async Task<PendingVersion?> ReadAsync(IQueryable<PendingVersionRecord> versions, CancellationToken ct)
    {
        if (await versions.AsNoTracking().SingleOrDefaultAsync(ct) is not { } version ||
            await db.Works.AsNoTracking().Where(g => g.Id == version.WorkId && g.RetiredAt == null)
                .Select(g => new { g.WorkspaceId, g.Title }).SingleOrDefaultAsync(ct) is not { } work) return null;
        return new(version.Id, version.WorkId, work.WorkspaceId, work.Title, version.Subject, version.State,
            Read(version.PlanJson), version.Problem, version.LinkEndsAt);
    }

    private static VersionPlan Read(string plan) => JsonSerializer.Deserialize<VersionPlan>(plan, JsonSerializerOptions.Web)!;

    private static string Write(VersionPlan plan) => JsonSerializer.Serialize(plan, JsonSerializerOptions.Web);
}
