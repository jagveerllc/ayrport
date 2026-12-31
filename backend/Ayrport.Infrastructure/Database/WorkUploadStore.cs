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
            ArchivePath = upload.ArchivePath, CreatedAt = upload.CreatedAt, Version = upload.Version,
            ReleaseSchema = upload.ReleaseSchema
        });

    public async Task<UploadView?> GetAsync(Guid uploadId, Guid workId, string workspaceId,
        CancellationToken ct = default)
    {
        var upload = await db.WorkUploads.AsNoTracking().SingleOrDefaultAsync(u =>
            u.Id == uploadId && u.WorkId == workId && u.WorkspaceId == workspaceId, ct);
        return upload is null ? null : new UploadView(upload.Id, workId, upload.Status.ToString(),
            upload.ArchiveBytes, upload.ReleaseId, upload.ErrorCode, upload.ErrorFile);
    }
}
