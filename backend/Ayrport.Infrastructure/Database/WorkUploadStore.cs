using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Package uploads' rows (<see cref="IWorkUploadStore"/>).</summary>
public sealed class WorkUploadStore(AyrportDbContext db) : IWorkUploadStore
{
    public void Add(NewUpload upload) =>
        db.WorkUploads.Add(new WorkUploadRecord
        {
            Id = upload.Id, WorkId = upload.WorkId, WorkspaceId = upload.WorkspaceId,
            CreatedBySubject = upload.CreatedBySubject, Status = WorkUploadStatus.Pending,
            ArchiveBytes = upload.ArchiveBytes, ArchiveSha256 = upload.ArchiveSha256,
            ArchivePath = upload.ArchivePath, CreatedAt = upload.CreatedAt, DraftRevision = upload.DraftRevision
        });

    public async Task<UploadView?> GetAsync(Guid uploadId, string workspaceId, CancellationToken ct = default) =>
        await (from u in db.WorkUploads.AsNoTracking()
               where u.Id == uploadId && u.WorkspaceId == workspaceId
               join r in db.WorkReleases on u.ReleaseId equals r.Id into releases
               from release in releases.DefaultIfEmpty()
               select new UploadView(u.Id, u.Status.ToString(), u.ArchiveBytes, u.WorkId, u.ReleaseId, release.Version,
                   release.Fingerprint, u.ErrorCode, u.ErrorPlace, u.ErrorRule)).SingleOrDefaultAsync(ct);
}
