using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Storage;

/// <summary>What the publisher may do at the moment their upload is committed.</summary>
/// <param name="Titles">How many titles the workspace may have; null for any number.</param>
public sealed record PublisherRights(int? RetainedLimitMb, bool CanActivate, int? Titles = null);

/// <summary>The plan or the role that allowed the upload ended before it was committed.</summary>
public sealed class PublishingEndedException() : Exception("The publisher no longer has publishing access.");

/// <summary>
/// The database side of an upload's end, the same for the development worker and the hosted one: a checked file becomes a
/// version of the title that it belongs to, or of a new one, or the upload fails with a code its publisher can act on. The
/// workers only differ in how they run the processor and where they keep the files.
/// </summary>
public sealed class ReleaseCommitter(AyrportDbContext db, IWorkspaceEntitlements entitlements, IWorkspaceMemberships memberships,
    IWorkMediaStorage pictures, TimeProvider clock, ILogger logger, FoundingCatalogOptions? founding = null)
{
    private Guid? _sent;

    public static ReleaseCommitter For(IServiceProvider scope, TimeProvider clock, ILogger logger) =>
        new(scope.GetRequiredService<AyrportDbContext>(), scope.GetRequiredService<IWorkspaceEntitlements>(),
            scope.GetRequiredService<IWorkspaceMemberships>(), scope.GetRequiredService<IWorkMediaStorage>(), clock, logger,
            scope.GetService<FoundingCatalogOptions>());

    /// <summary>
    /// The workspace's limits, and whether the uploader may still publish: an expired or removed publisher
    /// can't activate an upload that waited. Asks the control plane, so call it while no lock is held.
    /// </summary>
    public async Task<PublisherRights> RightsAsync(WorkUploadRecord upload, CancellationToken ct)
    {
        if (founding?.Allows(upload.CreatedBySubject, upload.WorkspaceId) == false)
            throw new PublishingEndedException();
        var entitlement = await entitlements.GetAsync(upload.WorkspaceId, ct);
        var membership = await memberships.GetAsync(upload.WorkspaceId, upload.CreatedBySubject, ct);
        return new PublisherRights(entitlement?.Limit("retained_bytes_mb"), WorkAccess.CanPublish(upload.WorkspaceId,
            upload.CreatedBySubject, membership, entitlement, clock.GetUtcNow()) == AccessDecision.Allowed, entitlement?.Limit("games"));
    }

    /// <summary>
    /// Whether the version can be kept, before anything is copied for it; the commit asks again under the quota lock.
    /// </summary>
    public async Task RequireRoomAsync(WorkUploadRecord upload, CheckedWork work, PublisherRights rights, CancellationToken ct)
    {
        if (!rights.CanActivate) throw new PublishingEndedException();
        await RetainedStorageQuota.EnsureFitsAsync(db, upload.WorkspaceId, work.Bytes, rights.RetainedLimitMb, ct);
    }

    /// <summary>
    /// Sends the cover to where pictures are made ready for the pages (docs/publishing.md, "Pictures"), before the commit records
    /// it. Null when the title has it already.
    /// </summary>
    /// <param name="files">The directory with the files of the work.</param>
    public async Task<WorkMediaRecord?> SendCoverAsync(WorkUploadRecord upload, CheckedWork work, string files, CancellationToken ct)
    {
        var (contents, sha256) = Cover(work);
        if (!pictures.CanUpload || await db.WorkMedia.AnyAsync(m => m.Kind == WorkMediaKind.Cover && m.SourceSha256 == sha256 &&
                m.DeletedAt == null && m.Status != WorkMediaStatus.Failed && db.Works.Any(g => g.Id == m.WorkId &&
                    g.WorkspaceId == upload.WorkspaceId && g.FileId == contents.Id && g.RetiredAt == null), ct)) return null;
        var path = Path.Combine(files, contents.Cover.File.Replace('/', Path.DirectorySeparatorChar));
        var record = new WorkMediaRecord
        {
            Id = Guid.NewGuid(), Kind = WorkMediaKind.Cover, AltText = "", Status = WorkMediaStatus.Pending,
            SourceBytes = new FileInfo(path).Length, SourceSha256 = sha256, CreatedBySubject = upload.CreatedBySubject
        };
        try
        {
            if (record.SourceBytes > WorkMediaLimits.MaxBytes)
                throw new MediaRejectedException(MediaRejectedException.TooLarge, "The cover is too large.");
            var picture = await File.ReadAllBytesAsync(path, ct);
            var header = ImageHeaderInspector.Inspect(picture);
            (record.SourceFormat, record.SourceWidth, record.SourceHeight) = (header.Format, header.Width, header.Height);
            _sent = record.Id;
            await pictures.SaveSourceAsync(record.Id, picture, ct);
        }
        catch (MediaRejectedException refused)
        {
            // The file is right, and Ayrport can't show its cover: its editors read why beside the other pictures.
            (record.Status, record.ErrorCode) = (WorkMediaStatus.Failed, refused.Code);
        }
        return record;
    }

    /// <summary>Removes the cover that was sent when no commit took it. Call it at the end, whatever happened.</summary>
    public async Task DropCoverAsync()
    {
        if (_sent is not { } id) return;
        try
        {
            if (!await db.WorkMedia.AnyAsync(m => m.Id == id, CancellationToken.None)) await pictures.DeleteAsync(id, CancellationToken.None);
        }
        catch (Exception error) { logger.LogWarning(error, "The unused cover {MediaId} stays until the retention pass", id); }
    }

    /// <summary>
    /// Adds the version in the caller's transaction, which the caller commits. It takes the workspace's quota lock first, so a
    /// concurrent commit (another file or an image) can't pass the same checks, and reads the title only then, so an edit made
    /// while the files were copied is no conflict. Returns the version, which is an older one when the title had it already with
    /// the same content: then nothing refers to the copied files.
    /// </summary>
    public async Task<Guid> CommitAsync(WorkUploadRecord upload, CheckedWork work, WorkMediaRecord? cover,
        IReadOnlyDictionary<string, long> brotli, string storageKey, PublisherRights rights, CancellationToken ct)
    {
        if (!rights.CanActivate) throw new PublishingEndedException();
        if (upload.ArchiveSha256 != work.Sha256)
            throw new InvalidDataException("The upload changed.");
        var (contents, coverSha256) = Cover(work);
        await WorkspaceQuotaLock.AcquireAsync(db, upload.WorkspaceId, ct);
        var now = clock.GetUtcNow();
        var pinned = await db.ProjectSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == upload.Id, ct);
        var title = await FindTitleAsync(upload, contents.Id, ct);
        if (title is not null)
        {
            if (title.IsHidden) throw Refused(PackageRejections.WorkRetired);
            if (pinned is null && await db.RemixCopies.AnyAsync(copy => copy.WorkId == title.Id, ct)) throw Refused(PackageRejections.Remix);
            var versions = await db.WorkReleases.Where(r => r.WorkId == title.Id && r.Version == contents.Version)
                .Select(r => new { r.Id, r.Fingerprint, r.IsValidated }).ToListAsync(ct);
            if (versions.Any(r => r.Fingerprint != work.Fingerprint)) throw Refused(PackageRejections.VersionExists, contents.Version);
            if (versions.Find(r => r.IsValidated) is { } same)
            {
                await FinishAsync(same.Id, title.Id);
                return same.Id;
            }
        }
        await RetainedStorageQuota.EnsureFitsAsync(db, upload.WorkspaceId, work.Bytes, rights.RetainedLimitMb, ct);
        title ??= await AddTitleAsync(upload, contents, rights, now, ct);
        if (pinned is not null && (pinned.WorkId != title.Id || pinned.OutputSha256 != work.Sha256))
            throw new InvalidDataException("The upload isn't what was made from the project.");
        await FinishAsync(upload.Id, title.Id);

        var release = new WorkReleaseRecord
        {
            Id = upload.Id, WorkId = title.Id, Version = contents.Version, Fingerprint = work.Fingerprint, ContentsJson = work.Contents,
            CoverSha256 = coverSha256, Sha256 = work.Sha256, PackageBytes = work.PackageBytes, SourceBytes = work.SourceBytes,
            StorageKey = storageKey, IsValidated = true, CreatedAt = now, InactiveSince = now
        };
        db.WorkReleases.Add(release);
        db.ReleaseFiles.AddRange(work.Files.Select(file => new ReleaseFileRecord
        {
            ReleaseId = upload.Id, Path = file.Path, Bytes = file.Bytes, Sha256 = file.Sha256, Type = file.Type, IsOpen = file.IsOpen,
            BrotliBytes = brotli.TryGetValue(file.Path, out var encoded) ? encoded : null
        }));
        // Only an explicit activation changes the version that people get. Until the first one, the newest says what the title is.
        if (title.ActiveReleaseId is null)
        {
            title.Describe(release);
            title.UpdatedAt = now;
        }
        await AddCoverAsync(title.Id, coverSha256, cover, now, ct);
        await db.SaveChangesAsync(ct);
        // The release trigger increments the counter. Only advance the draft if the creator
        // has not edited it or received a competing release while processing was in flight.
        if (pinned is not null)
        {
            var next = pinned.ReleaseRevision + 1;
            await db.WorkDrafts.Where(d => d.WorkId == title.Id && d.Revision == pinned.Revision &&
                    d.ReleaseRevision == pinned.ReleaseRevision && db.Set<ReleaseRevisionRecord>()
                        .Any(r => r.WorkId == d.WorkId && r.Revision == next))
                .ExecuteUpdateAsync(set => set.SetProperty(d => d.ReleaseRevision, next), ct);
        }
        return upload.Id;

        // Only while it is still processing; the upload's row stays locked until the commit.
        async Task FinishAsync(Guid releaseId, Guid workId)
        {
            if (!await UploadTransitions.FinishAsync(db, upload.Id, WorkUploadStatus.Ready, null, releaseId, now, ct, workId))
                throw new UploadNoLongerProcessingException();
        }
    }

    private static PackageRejectedException Refused(string code, string? place = null) => new(code, "The version can't be added: " + code, place);

    private static (WorkContents Contents, string CoverSha256) Cover(CheckedWork work)
    {
        var contents = WorkContents.Read(work.Contents);
        return (contents, work.Files.Single(file => file.Path == contents.Cover.File).Sha256);
    }

    /// <summary>The title that the upload named, or the workspace's title with the file's id. Null when it is a new one.</summary>
    private async Task<WorkRecord?> FindTitleAsync(WorkUploadRecord upload, Guid fileId, CancellationToken ct)
    {
        var known = await db.Works.Where(g => g.WorkspaceId == upload.WorkspaceId && g.FileId == fileId && g.RetiredAt == null)
            .Select(g => (Guid?)g.Id).SingleOrDefaultAsync(ct);
        if ((upload.WorkId ?? known) is not { } id) return null;
        var title = await WorkRecord.LockAsync(db, id, ct);
        if (title is not { RetiredAt: null } || title.WorkspaceId != upload.WorkspaceId) throw Refused(PackageRejections.WorkRetired);
        return title.FileId == fileId || title.FileId is null && known is null ? title : throw Refused(PackageRejections.OtherWork);
    }

    private async Task<WorkRecord> AddTitleAsync(WorkUploadRecord upload, WorkContents contents, PublisherRights rights, DateTimeOffset now,
        CancellationToken ct)
    {
        if (rights.Titles is { } most &&
            await db.Works.CountAsync(g => g.WorkspaceId == upload.WorkspaceId && g.RetiredAt == null, ct) >= most)
            throw Refused(PackageRejections.TitleLimit);
        var choices = TitleSlug.Choices(contents.Title);
        var taken = await db.Works.Where(g => g.WorkspaceId == upload.WorkspaceId && choices.Contains(g.Slug)).Select(g => g.Slug).ToListAsync(ct);
        var title = new WorkRecord
        {
            Id = Guid.NewGuid(), WorkspaceId = upload.WorkspaceId, Slug = choices.First(slug => !taken.Contains(slug)),
            Title = contents.Title, Description = contents.Description, CreatedAt = now, UpdatedAt = now
        };
        db.Works.Add(title);
        // The upload's row refers to it.
        await db.SaveChangesAsync(ct);
        return title;
    }

    private async Task AddCoverAsync(Guid workId, string sha256, WorkMediaRecord? cover, DateTimeOffset now, CancellationToken ct)
    {
        var same = db.WorkMedia.Where(m => m.WorkId == workId && m.Kind == WorkMediaKind.Cover && m.SourceSha256 == sha256 && m.DeletedAt == null);
        // Young again, so that the sweep of covers without a version (RemoveUnusedCoversAsync) doesn't take it at this moment.
        if (await same.Where(m => m.Status != WorkMediaStatus.Failed)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.CreatedAt, now), ct) > 0 || cover is null) return;
        await same.ExecuteUpdateAsync(set => set.SetProperty(m => m.DeletedAt, now), ct);
        (cover.WorkId, cover.CreatedAt) = (workId, now);
        if (cover.Status == WorkMediaStatus.Failed) (cover.ProcessedAt, cover.ArtifactsDeletedAt) = (now, now);
        db.WorkMedia.Add(cover);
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
            // The code tells the publisher what to change. What the processor said was accepted before (PackageRejection.Accept).
            case PackageRejectedException refused:
                logger.LogInformation("Upload {UploadId} was refused: {Code}", uploadId, refused.Code);
                await FailAsync(uploadId, PackageRejection.Of(refused)!, ct);
                return true;
            // Output that doesn't verify, or a work that is gone.
            case InvalidDataException:
                logger.LogWarning(error, "Upload {UploadId} failed validation", uploadId);
                await FailAsync(uploadId, PackageRejections.InvalidPackage, ct);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Records why the upload failed, unless it expired meanwhile. Leaves out what the commit had begun.</summary>
    public Task FailAsync(Guid uploadId, string code, CancellationToken ct) => FailAsync(uploadId, new PackageRejection(code), ct);

    private async Task FailAsync(Guid uploadId, PackageRejection error, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await UploadTransitions.FinishAsync(db, uploadId, WorkUploadStatus.Failed, error, null, clock.GetUtcNow(), ct);
    }
}
