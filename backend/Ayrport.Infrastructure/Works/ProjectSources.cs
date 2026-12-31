using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Format;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts.Problems;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Works;

/// <summary>
/// Reserve an immutable copy and its exact file IDs under the workspace lock. No transaction spans the packing.
/// A committed upload owns its reservation until the release/failure triggers of the first migration run.
/// </summary>
public sealed class ProjectSources(AyrportDbContext db, DraftAccess access, IDraftStore drafts, IDraftFiles files,
    IWorkUploadStore uploads, IPackageUploadStorage storage, IWorkspaceEntitlements entitlements, TimeProvider clock)
    : IProjectSources
{
    public async Task<StudioResult<UploadView>> UploadAsync(MakeVersionCommand request, long maxBytes, CancellationToken ct)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, ct) is null) return StudioOutcome.NotFound;
        var id = Guid.NewGuid();
        if (await ReserveAsync(id, request, ct) is { } result) return result;
        var queued = false;
        try
        {
            var body = await PackAsync(id, request.WorkId, maxBytes, ct);
            if (body.Outcome != PackageStoreOutcome.Stored)
                return body.Outcome == PackageStoreOutcome.Busy ? StudioOutcome.UploadsBusy : StudioOutcome.PackageTooLarge;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var now = clock.GetUtcNow();
            if (!await access.LockForEditAsync(request.WorkspaceId, request.WorkId, request.Subject, ct))
                return StudioOutcome.NotFound;
            if (!(await drafts.StateAsync(request.WorkId, ct)).Matches(request.Revision, request.ReleaseRevision) ||
                await db.ProjectSources.Where(s => s.Id == id && s.ExpiresAt > now)
                    .ExecuteUpdateAsync(set => set.SetProperty(s => s.OutputSha256, body.Sha256)
                        .SetProperty(s => s.ExpiresAt, (DateTimeOffset?)null), ct) != 1) return StudioOutcome.DraftConflict;
            uploads.Add(new NewUpload(id, request.WorkId, request.WorkspaceId, request.Subject!, body.Bytes,
                body.Sha256, body.ArchivePath, now));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            queued = true;
            return StudioResult<UploadView>.Ok(new UploadView(id, "Pending", body.Bytes, request.WorkId));
        }
        finally
        {
            if (!queued)
            {
                // If the commit's reply was lost, leave the worker's input intact.
                await db.ProjectSources.Where(s => s.Id == id && s.ExpiresAt != null).ExecuteDeleteAsync(CancellationToken.None);
                if (!await db.WorkUploads.AnyAsync(u => u.Id == id, CancellationToken.None))
                    await storage.DiscardAsync(id, CancellationToken.None);
            }
        }
    }

    private async Task<StoredPackage> PackAsync(Guid id, Guid workId, long maxBytes, CancellationToken ct)
    {
        var content = await db.ProjectSources.AsNoTracking().Where(s => s.Id == id).Select(s => s.Content).SingleAsync(ct);
        var pinned = await (from pin in db.ProjectSourceFiles.AsNoTracking()
                            join file in db.WorkDraftFiles on pin.FileId equals file.Id
                            where pin.SourceId == id
                            select new { file.Sha256, file.Id, file.Bytes })
            .ToDictionaryAsync(file => file.Sha256, file => new DraftFile(file.Id, file.Bytes), StringComparer.Ordinal, ct);
        var title = await db.Works.Where(g => g.Id == workId).Select(g => g.FileId ?? g.Id).SingleAsync(ct);
        var parts = ProjectParts.Of(JsonSerializer.Deserialize<JsonElement>(content), title, Stored);
        try
        {
            return await storage.MakeAsync(id, async (to, token) =>
            {
                var made = await AyrPack.WriteAsync(parts, to, new AyrLimits(File: maxBytes), token);
                await RefuseOtherVersionAsync(workId, made, token);
            }, maxBytes, ct);
        }
        catch (AyrException error) when (error.Answer == AyrAnswer.Size) { return new StoredPackage(PackageStoreOutcome.TooLarge); }
        catch (AyrException error) { throw ProjectParts.Refusal(error); }

        AyrPart Stored(string path, string sha256) => new(path, token => Task.FromResult(Read(pinned[sha256].Id, token)))
            { Known = (pinned[sha256].Bytes, sha256) };
    }

    /// <summary>A stored file as something to read, without keeping all of it in memory or on the disk.</summary>
    private Stream Read(Guid file, CancellationToken ct)
    {
        var pipe = new Pipe();
        _ = Task.Run(async () =>
        {
            Exception? failed = null;
            try { await files.CopyAsync(file, pipe.Writer.AsStream(leaveOpen: true), ct); }
            catch (Exception error) { failed = error; }
            await pipe.Writer.CompleteAsync(failed);
        }, CancellationToken.None);
        return pipe.Reader.AsStream();
    }

    /// <summary>The check would refuse it later. Said now, the maker is still looking.</summary>
    private async Task RefuseOtherVersionAsync(Guid workId, AyrFile made, CancellationToken ct)
    {
        var version = made.Contents.GetProperty("version").GetString()!;
        if (await db.WorkReleases.AnyAsync(r => r.WorkId == workId && r.Version == version && r.Fingerprint != made.Fingerprint, ct))
            throw new RuleException(400, PackageRejections.Explain(PackageRejections.VersionExists, version));
    }

    private async Task<StudioResult<UploadView>?> ReserveAsync(Guid id, MakeVersionCommand request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var workId = request.WorkId;
        if (!await access.LockForEditAsync(request.WorkspaceId, workId, request.Subject, ct)) return StudioOutcome.NotFound;
        var now = clock.GetUtcNow();
        var same = db.ProjectSources.Where(s => s.WorkId == workId && s.Revision == request.Revision &&
            s.ReleaseRevision == request.ReleaseRevision);
        await same.Where(s => s.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        if (await same.Select(s => (Guid?)s.Id).SingleOrDefaultAsync(ct) is { } existing)
            return await uploads.GetAsync(existing, request.WorkspaceId, ct) is { } upload
                ? StudioResult<UploadView>.Ok(upload) : StudioOutcome.UploadInProgress;
        if (!(await drafts.StateAsync(workId, ct)).Matches(request.Revision, request.ReleaseRevision))
            return StudioOutcome.DraftConflict;
        var draft = await db.WorkDrafts.AsNoTracking().SingleAsync(d => d.WorkId == workId, ct);
        var project = JsonSerializer.Deserialize<JsonElement>(draft.Content);
        if (draft.ReleaseRevision != request.ReleaseRevision) return StudioOutcome.DraftConflict;
        if (ArtifactProject.CompilerFor(project) is not { } recipe || !ArtifactOutput.Ready(project))
            throw new RuleException(400, "The project isn't ready to become a version: it needs an ayr.json and the work's own files. Build it first if it is made by a build.");
        var limits = await entitlements.GetAsync(request.WorkspaceId, ct);
        if (!await RetainedStorage.FitsAsync(db, request.WorkspaceId, draft.Bytes, limits?.Limit("retained_bytes_mb"), ct))
            return StudioOutcome.StorageFull;

        // Only files named by the draft have a null expiry. Concurrent identical uploads may have duplicate rows.
        var held = await db.WorkDraftFiles.AsNoTracking().Where(f => f.WorkId == workId && f.Stored && f.ExpiresAt == null)
            .Select(f => new { f.Id, f.Sha256 }).ToArrayAsync(ct);
        var pins = held.DistinctBy(f => f.Sha256).OrderBy(f => f.Sha256, StringComparer.Ordinal).ToArray();
        if (!ArtifactProject.MatchesFiles(project, pins.Select(f => f.Sha256).ToArray()))
            return StudioOutcome.DraftConflict;
        var input = string.Join('\n', new[] { draft.Content }.Concat(pins.Select(f => f.Sha256)));
        db.ProjectSources.Add(new ProjectSourceRecord
        {
            Id = id, WorkId = workId, Revision = draft.Revision, ReleaseRevision = request.ReleaseRevision,
            BaseReleaseId = draft.ReleaseId, Content = draft.Content, Bytes = draft.Bytes,
            Compiler = recipe, ExpiresAt = now.AddHours(1),
            InputSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)))
        });
        db.ProjectSourceFiles.AddRange(pins.Select(file => new ProjectSourceFileRecord { SourceId = id, FileId = file.Id }));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return null;
    }

    public async Task<ProjectSource?> FindAsync(Guid workId, Guid releaseId, CancellationToken ct)
    {
        var row = await (from source in db.ProjectSources.AsNoTracking()
                         join release in db.WorkReleases on source.ReleaseId equals release.Id
                         where release.IsValidated && release.WorkId == workId && source.WorkId == workId &&
                             release.Id == releaseId && source.OutputSha256 == release.Sha256
                         select new
                         {
                             Source = source,
                             Files = (from pin in db.ProjectSourceFiles
                                      join file in db.WorkDraftFiles on pin.FileId equals file.Id
                                      where pin.SourceId == source.Id && file.WorkId == workId
                                      orderby file.Sha256
                                      select file.Sha256).ToArray()
                         }).SingleOrDefaultAsync(ct);
        return row is { Source: var s } ? new ProjectSource(JsonSerializer.Deserialize<JsonElement>(s.Content), row.Files,
            s.Revision, s.BaseReleaseId, s.Compiler, s.InputSha256, s.OutputSha256!) : null;
    }
}
