using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Works;

/// <summary>
/// Reserve an immutable copy and its exact file IDs under the workspace lock. No transaction spans body I/O.
/// A committed upload owns its reservation until the release/failure triggers in the ProjectSources migration run.
/// </summary>
public sealed class ProjectSources(AyrportDbContext db, DraftAccess access, IDraftStore drafts,
    IGameUploadStore uploads, IPackageUploadStorage storage, IWorkspaceEntitlements entitlements, TimeProvider clock)
    : IProjectSources
{
    public async Task<StudioResult<UploadView>> UploadAsync(UploadPackageCommand request, ProjectRevision revision,
        long maxBytes, CancellationToken ct)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.GameId, request.Subject, ct)
            is not { Kind: PublicationKinds.Game }) return StudioOutcome.NotFound;
        var id = Guid.NewGuid();
        if (await ReserveAsync(id, request, revision, ct) is { } result) return result;
        var queued = false;
        try
        {
            var body = await storage.StoreAsync(id, request.Body, maxBytes, ct);
            if (body.Outcome == PackageStoreOutcome.TooLarge) return StudioOutcome.PackageTooLarge;
            if (body.Outcome != PackageStoreOutcome.Stored) return StudioOutcome.EmptyPackage;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var now = clock.GetUtcNow();
            if (!await access.LockForEditAsync(request.WorkspaceId, request.GameId, request.Subject, ct))
                return StudioOutcome.NotFound;
            if (request.ReleaseSchema is not null &&
                !(await drafts.StateAsync(request.GameId, ct)).Matches(revision.Draft, revision.Releases))
                return StudioOutcome.DraftConflict;
            // Claim the same redeemed test only once. Cancellation or an edit wins before this transaction.
            if (revision.BuildId is { } buildId && await db.ArtifactTests.Where(r =>
                    r.Id == buildId && r.GameId == request.GameId && r.WorkspaceId == request.WorkspaceId &&
                    r.Subject == request.Subject && r.SessionHash != null && r.ExpiresAt > now &&
                    r.Revision == revision.Draft && r.ReleaseRevision == revision.Releases)
                .ExecuteDeleteAsync(ct) != 1) return StudioOutcome.DraftConflict;
            if (await db.ProjectSources.Where(s => s.Id == id && s.ExpiresAt > now)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.OutputSha256, body.Sha256)
                    .SetProperty(s => s.ExpiresAt, (DateTimeOffset?)null), ct) != 1) return StudioOutcome.DraftConflict;
            uploads.Add(new NewUpload(id, request.GameId, request.WorkspaceId, request.Subject!, body.Bytes,
                body.Sha256, body.ArchivePath, now, ReleaseDetails.Version(request.Version), request.ReleaseSchema));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            queued = true;
            return StudioResult<UploadView>.Ok(new UploadView(id, request.GameId, "Pending", body.Bytes, null, null));
        }
        finally
        {
            if (!queued)
            {
                // If the commit's reply was lost, leave the worker's input intact.
                await db.ProjectSources.Where(s => s.Id == id && s.ExpiresAt != null).ExecuteDeleteAsync(CancellationToken.None);
                if (!await db.GameUploads.AnyAsync(u => u.Id == id, CancellationToken.None))
                    await storage.DiscardAsync(id, CancellationToken.None);
            }
        }
    }

    private async Task<StudioResult<UploadView>?> ReserveAsync(Guid id, UploadPackageCommand request,
        ProjectRevision revision, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var gameId = request.GameId;
        if (!await access.LockForEditAsync(request.WorkspaceId, gameId, request.Subject, ct)) return StudioOutcome.NotFound;
        var now = clock.GetUtcNow();
        var same = db.ProjectSources.Where(s => s.GameId == gameId && s.Revision == revision.Draft &&
            s.ReleaseRevision == revision.Releases);
        await same.Where(s => s.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        if (await same.Select(s => new { s.Id, s.Compiler }).SingleOrDefaultAsync(ct) is { } existing)
        {
            if (!existing.Compiler.EndsWith("/" + revision.Mode, StringComparison.Ordinal)) return StudioOutcome.DraftConflict;
            var upload = await uploads.GetAsync(existing.Id, gameId, request.WorkspaceId, ct);
            if (upload is null) return StudioOutcome.UploadInProgress;
            if (!await db.GameUploads.AnyAsync(row => row.Id == existing.Id &&
                    row.ReleaseSchema == request.ReleaseSchema, ct))
                return StudioOutcome.DraftConflict;
            return StudioResult<UploadView>.Ok(upload);
        }
        if (!(await drafts.StateAsync(gameId, ct)).Matches(revision.Draft, revision.Releases))
            return StudioOutcome.DraftConflict;
        var draft = await db.WorkDrafts.AsNoTracking().SingleAsync(d => d.GameId == gameId, ct);
        var project = JsonSerializer.Deserialize<JsonElement>(draft.Content);
        var kit = GameProject.CompilerFor(project);
        var artifact = ArtifactProject.IsArtifact(project);
        if (artifact != (request.ReleaseSchema == GamePackageManifest.ArtifactSchemaVersion) ||
            artifact && (revision.Mode != "full" || !ArtifactOutput.Ready(project)))
            return StudioOutcome.DraftConflict;
        if (draft.ReleaseRevision != revision.Releases || kit == null ||
            revision.Mode == "standalone" && project.GetProperty("levels").GetArrayLength() < 2)
            return StudioOutcome.DraftConflict;
        var limits = await entitlements.GetAsync(request.WorkspaceId, ct);
        if (!await RetainedStorage.FitsAsync(db, request.WorkspaceId, draft.Bytes, limits?.Limit("retained_bytes_mb"), ct))
            return StudioOutcome.StorageFull;

        // Only files named by the draft have a null expiry. Concurrent identical uploads may have duplicate rows.
        var held = await db.WorkDraftFiles.AsNoTracking().Where(f => f.GameId == gameId && f.Stored && f.ExpiresAt == null)
            .Select(f => new { f.Id, f.Sha256 }).ToArrayAsync(ct);
        var files = held.DistinctBy(f => f.Sha256).OrderBy(f => f.Sha256, StringComparer.Ordinal).ToArray();
        if (artifact && !ArtifactProject.MatchesFiles(project, files.Select(f => f.Sha256).ToArray()))
            return StudioOutcome.DraftConflict;
        var input = string.Join('\n', new[] { draft.Content }.Concat(files.Select(f => f.Sha256)));
        db.ProjectSources.Add(new ProjectSourceRecord
        {
            Id = id, GameId = gameId, Revision = draft.Revision, ReleaseRevision = revision.Releases,
            BaseReleaseId = draft.ReleaseId, Content = draft.Content, Bytes = draft.Bytes,
            Compiler = $"{kit}/{revision.Mode}", ExpiresAt = now.AddHours(1),
            InputSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)))
        });
        db.ProjectSourceFiles.AddRange(files.Select(file => new ProjectSourceFileRecord { SourceId = id, FileId = file.Id }));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return null;
    }

    public async Task<ProjectSource?> FindAsync(Guid gameId, Guid releaseId, CancellationToken ct)
    {
        var row = await (from source in db.ProjectSources.AsNoTracking()
                         join release in db.GameReleases on source.ReleaseId equals release.Id
                         where release.IsValidated && release.GameId == gameId && source.GameId == gameId &&
                             release.Id == releaseId && source.OutputSha256 == release.Sha256
                         select new
                         {
                             Source = source,
                             Files = (from pin in db.ProjectSourceFiles
                                      join file in db.WorkDraftFiles on pin.FileId equals file.Id
                                      where pin.SourceId == source.Id && file.GameId == gameId
                                      orderby file.Sha256
                                      select file.Sha256).ToArray()
                         }).SingleOrDefaultAsync(ct);
        if (row is not { Source: var s }) return null;
        var compiler = s.Compiler.Split('/', 2);
        return new ProjectSource(JsonSerializer.Deserialize<JsonElement>(s.Content), row.Files,
            s.Revision, s.BaseReleaseId, compiler[0], compiler[1], s.InputSha256, s.OutputSha256!);
    }
}
