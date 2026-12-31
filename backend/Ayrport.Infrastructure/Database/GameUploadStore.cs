using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Package uploads' rows (<see cref="IGameUploadStore"/>).</summary>
public sealed class GameUploadStore(AyrportDbContext db) : IGameUploadStore
{
    public void Add(NewUpload upload) =>
        db.GameUploads.Add(new GameUploadRecord
        {
            Id = upload.Id, GameId = upload.GameId, WorkspaceId = upload.WorkspaceId,
            CreatedBySubject = upload.CreatedBySubject, Status = GameUploadStatus.Pending,
            ArchiveBytes = upload.ArchiveBytes, ArchiveSha256 = upload.ArchiveSha256,
            ArchivePath = upload.ArchivePath, CreatedAt = upload.CreatedAt, Version = upload.Version,
            ReleaseSchema = upload.ReleaseSchema
        });

    public async Task<UploadView?> GetAsync(Guid uploadId, Guid gameId, string workspaceId,
        CancellationToken ct = default)
    {
        var upload = await db.GameUploads.AsNoTracking().SingleOrDefaultAsync(u =>
            u.Id == uploadId && u.GameId == gameId && u.WorkspaceId == workspaceId, ct);
        return upload is null ? null : new UploadView(upload.Id, gameId, upload.Status.ToString(),
            upload.ArchiveBytes, upload.ReleaseId, upload.ErrorCode, upload.ErrorFile);
    }
}
