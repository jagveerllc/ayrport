using Ayrport.Api.Remixes;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Storage;

/// <summary>What the publisher may do at the moment their upload is committed.</summary>
public sealed record PublisherRights(int? RetainedLimitMb, bool CanActivate);

/// <summary>The plan or the role that allowed the upload ended before it was committed.</summary>
public sealed class PublishingEndedException() : Exception("The publisher no longer has publishing access.");

/// <summary>
/// The database side of an upload's end, the same for the development worker and the hosted one: a verified package
/// becomes a release, or the upload fails with a code its publisher can act on. The workers only differ in how they
/// run the processor and where they keep the files.
/// </summary>
public sealed class ReleaseCommitter(AyrportDbContext db, IWorkspaceEntitlements entitlements,
    IWorkspaceMemberships memberships, TimeProvider clock, ILogger logger, FoundingCatalogOptions? founding = null)
{
    public static ReleaseCommitter For(IServiceProvider scope, TimeProvider clock, ILogger logger) =>
        new(scope.GetRequiredService<AyrportDbContext>(), scope.GetRequiredService<IWorkspaceEntitlements>(),
            scope.GetRequiredService<IWorkspaceMemberships>(), clock, logger, scope.GetService<FoundingCatalogOptions>());

    /// <summary>The kind of work the upload is for: it never changes, so it is enough to check the package.</summary>
    public async Task<string> KindAsync(GameUploadRecord upload, CancellationToken ct) =>
        await db.Games.Where(g => g.Id == upload.GameId && g.WorkspaceId == upload.WorkspaceId && g.RetiredAt == null)
            .Select(g => g.Kind).SingleOrDefaultAsync(ct)
        ?? throw new InvalidDataException("The upload's publication is unavailable.");

    /// <summary>
    /// The workspace's storage limit, and whether the uploader may still publish: an expired or removed publisher
    /// can't activate an upload that waited. Asks the control plane, so call it while no lock is held.
    /// </summary>
    public async Task<PublisherRights> RightsAsync(GameUploadRecord upload, CancellationToken ct)
    {
        if (founding?.Allows(upload.CreatedBySubject, upload.WorkspaceId) == false)
            throw new PublishingEndedException();
        var entitlement = await entitlements.GetAsync(upload.WorkspaceId, ct);
        var membership = await memberships.GetAsync(upload.WorkspaceId, upload.CreatedBySubject, ct);
        return new PublisherRights(entitlement?.Limit("retained_bytes_mb"), GameAccess.CanPublish(upload.WorkspaceId,
            upload.CreatedBySubject, membership, entitlement, clock.GetUtcNow()) == AccessDecision.Allowed);
    }

    /// <summary>
    /// Adds the release in the caller's transaction, which the caller commits. It takes the workspace's quota lock
    /// first, so a concurrent commit (another package or an image) can't pass the same storage check, and reads the
    /// game only then, so an edit made while the files were copied is no conflict.
    /// </summary>
    public async Task CommitAsync(GameUploadRecord upload, ProcessedPackage package,
        IReadOnlyDictionary<string, long> brotli, string storageKey, PublisherRights rights, CancellationToken ct)
    {
        var profile = package.Declarations.Artifact;
        if (profile is null || upload.ReleaseSchema != GamePackageManifest.ArtifactSchemaVersion)
            throw new PackageRejectedException(PackageRejections.InvalidManifest,
                "The requested release schema does not match the verified output.");
        if (!rights.CanActivate) throw new PublishingEndedException();
        if (upload.ArchiveSha256 != package.ArchiveSha256)
            throw new InvalidDataException("The upload changed.");
        await WorkspaceQuotaLock.AcquireAsync(db, upload.WorkspaceId, ct);
        await RetainedStorageQuota.EnsureFitsAsync(db, upload.WorkspaceId, package.TotalBytes, rights.RetainedLimitMb, ct);
        var now = clock.GetUtcNow();
        // Only while it is still processing; the upload's row stays locked until the commit.
        if (!await UploadTransitions.FinishAsync(db, upload.Id, GameUploadStatus.Ready, null, upload.Id, now, ct))
            throw new UploadNoLongerProcessingException();
        var game = await db.Games.SingleOrDefaultAsync(g => g.Id == upload.GameId &&
                g.WorkspaceId == upload.WorkspaceId && g.RetiredAt == null, ct)
            ?? throw new InvalidDataException("The upload's game is unavailable.");
        if (game.HiddenAt is not null || game.Kind != PublicationKinds.Game)
            throw new InvalidDataException("This title cannot receive a multimedia release.");
        var pinned = await db.ProjectSources.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == upload.Id, ct);
        if (pinned is not null &&
            (pinned.GameId != game.Id || pinned.OutputSha256 != package.ArchiveSha256 ||
             !ArtifactOutput.Matches(pinned.Compiler, pinned.Content, package.Files)))
            throw new PackageRejectedException(PackageRejections.InvalidManifest,
                "The uploaded files differ from the private project.");
        if (pinned is null && await db.RemixCopies.AnyAsync(copy => copy.GameId == game.Id, ct))
            throw new InvalidDataException("Rebuild this adaptation from its saved project.");

        // Only an explicit activation can change the live version.
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = upload.Id, GameId = game.Id, Sha256 = package.ArchiveSha256,
            ArtifactJson = profile.ToJson(), StorageKey = storageKey, IsValidated = true,
            CreatedAt = upload.CreatedAt, ValidatedAt = now, InactiveSince = now,
            Version = upload.Version
        });
        db.Set<ReleaseGameletRecord>().AddRange(package.Declarations.Samples.Select((sample, index) =>
            ReleaseGameletRecord.From(upload.Id, sample, index, package)));
        db.ReleaseFiles.AddRange(package.Files.Select(file => new ReleaseFileRecord
        {
            ReleaseId = upload.Id, Path = file.Path, Bytes = file.Bytes, Sha256 = file.Sha256,
            BrotliBytes = brotli.TryGetValue(file.Path, out var encoded) ? encoded : null
        }));
        await db.SaveChangesAsync(ct);
        // The release trigger increments the counter. Only advance the draft if the creator
        // has not edited it or received a competing release while processing was in flight.
        if (pinned is not null)
        {
            var next = pinned.ReleaseRevision + 1;
            await db.WorkDrafts.Where(d => d.GameId == game.Id && d.Revision == pinned.Revision &&
                    d.ReleaseRevision == pinned.ReleaseRevision && db.Set<ReleaseRevisionRecord>()
                        .Any(r => r.GameId == d.GameId && r.Revision == next))
                .ExecuteUpdateAsync(set => set.SetProperty(d => d.ReleaseRevision, next), ct);
        }
    }

    /// <summary>
    /// Records an error that ends the upload. False for any other, such as an unavailable control plane or bucket: the
    /// upload can be tried again.
    /// </summary>
    public async Task<bool> RefuseAsync(Guid uploadId, Exception error, CancellationToken ct)
    {
        switch (error)
        {
            case UploadNoLongerProcessingException:
                logger.LogInformation("Upload {UploadId} expired while it was processed", uploadId);
                return true;
            case RetainedQuotaExceededException:
                await FailAsync(uploadId, PackageRejections.RetainedQuotaExceeded, ct);
                return true;
            case PublishingEndedException:
                await FailAsync(uploadId, PackageRejections.PublishingEnded, ct);
                return true;
            // The package isn't one Ayrport can serve; the code tells the publisher what to change.
            case PackageRejectedException rejected:
                logger.LogInformation("Upload {UploadId} was refused: {Code}", uploadId, rejected.Code);
                await FailAsync(uploadId, PackageRejections.Accept(rejected.Code), ct, rejected.File);
                return true;
            // Output that doesn't verify, or a game that is gone.
            case InvalidDataException:
                logger.LogWarning(error, "Upload {UploadId} failed validation", uploadId);
                await FailAsync(uploadId, PackageRejections.InvalidPackage, ct);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Records why the upload failed, unless it expired meanwhile. Leaves out what the commit had begun.</summary>
    public async Task FailAsync(Guid uploadId, string code, CancellationToken ct, string? file = null)
    {
        db.ChangeTracker.Clear();
        await UploadTransitions.FinishAsync(db, uploadId, GameUploadStatus.Failed, code, null, clock.GetUtcNow(), ct, file);
    }
}
