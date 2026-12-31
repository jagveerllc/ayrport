using Ayrport.Application.Publishing;
using Ayrport.Domain.Media;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Puts a work's current details live (<see cref="IWorkLiveDetails"/>): the work row's live columns and every image's
/// live state, on the request's tracked rows, so they are saved with its other changes.
/// </summary>
public sealed class WorkLiveDetails(AyrportDbContext db) : IWorkLiveDetails
{
    public async Task GoLiveAsync(Guid workId, CancellationToken ct = default) =>
        await CopyAsync(db, await db.Works.SingleAsync(g => g.Id == workId, ct), ct);

    /// <summary>
    /// Copies <paramref name="work"/>'s details and its images' current state to what players see. The work and the
    /// images are tracked (an image the request changed keeps its change: the query returns the tracked row).
    /// </summary>
    internal static async Task CopyAsync(AyrportDbContext db, WorkRecord work, CancellationToken ct)
    {
        work.GoLive();
        foreach (var media in await db.WorkMedia.Where(m => m.WorkId == work.Id).ToListAsync(ct))
        {
            var visible = media.DeletedAt == null && media.Status == WorkMediaStatus.Ready;
            media.IsLive = visible;
            if (!visible) continue;
            media.LiveKind = media.Kind;
            media.LivePosition = media.Position;
            media.LiveAltText = media.AltText;
            media.LiveCaption = media.Caption;
        }
    }

    /// <summary>Keep player-facing details in sync with the new revision in the same transaction.</summary>
    internal static async Task RefreshListingAsync(AyrportDbContext db, WorkRecord work, DateTimeOffset now,
        CancellationToken ct)
    {
        work.MetadataRevision++;
        work.UpdatedAt = now;
        await CopyAsync(db, work, ct);
    }
}
