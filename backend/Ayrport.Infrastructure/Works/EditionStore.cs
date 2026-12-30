using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Works;

public sealed class EditionStore(AyrportDbContext db, TitleReader reader) : IEditionStore
{
    public Task LockQuotaAsync(string workspaceId, CancellationToken ct = default) =>
        WorkspaceQuotaLock.AcquireAsync(db, workspaceId, ct);

    public async Task<IReadOnlyDictionary<Guid, NativeImage>> ImagesAsync(Guid gameId, IReadOnlyCollection<Guid> ids,
        CancellationToken ct = default) =>
        await db.GameMedia.AsNoTracking().Where(i => i.GameId == gameId && i.DeletedAt == null &&
                i.Status == GameMediaStatus.Ready && i.Kind != GameMediaKind.Logo && ids.Contains(i.Id))
            .Select(i => new NativeImage(i.Id, i.AltText, i.Caption, i.SourceFormat.ContentType(),
                i.SourceFormat == ImageFormat.SvgAnim)).ToDictionaryAsync(i => i.Id, ct);

    public async Task<(int DurationSeconds, int[] Waveform)?> TrackAsync(Guid gameId, Guid audioId,
        CancellationToken ct = default) =>
        await db.AudioAssets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == audioId && a.GameId == gameId &&
            a.SourceAudioId == null && a.Status == "Ready" && a.Bytes > 0, ct) is { } audio ? (audio.DurationSeconds, audio.Waveform) : null;

    public async Task<(int StartSeconds, int DurationSeconds)?> ClipAsync(Guid gameId, Guid audioId, Guid clipId,
        CancellationToken ct = default) =>
        // One that was uploaded with the recording is in its row, and one that was cut later has a row of its own.
        await db.AudioAssets.AsNoTracking().SingleOrDefaultAsync(a => a.GameId == gameId && a.Status == "Ready" &&
            (a.Id == audioId && a.ClipAudioId == clipId && a.ClipBytes > 0 || a.Id == clipId && a.SourceAudioId == audioId), ct) is
            { ClipStartSeconds: { } start, ClipDurationSeconds: { } duration } ? (start, duration) : null;

    public Task<bool> FitsAsync(string workspaceId, long bytes, int? limitMb, CancellationToken ct = default) =>
        RetainedStorage.FitsAsync(db, workspaceId, bytes, limitMb, ct);

    public void Add(NewEdition edition) => db.GameReleases.Add(new GameReleaseRecord
    {
        Id = edition.ReleaseId, GameId = edition.GameId, NativeJson = edition.Json, NativeBytes = edition.Bytes,
        Sha256 = edition.Sha256, StorageKey = $"native/{edition.ReleaseId:N}", IsValidated = true,
        ValidatedAt = edition.CreatedAt, CreatedAt = edition.CreatedAt,
        InactiveSince = edition.Active ? null : edition.CreatedAt, Version = edition.Version
    });

    public async Task<StoredEdition?> FindAsync(Guid gameId, Guid? releaseId, bool preview,
        CancellationToken ct = default)
    {
        var releases = db.GameReleases.AsNoTracking()
            .Where(r => r.GameId == gameId && r.IsValidated && r.NativeJson != null);
        if (releaseId is { } id) releases = releases.Where(r => r.Id == id);
        if (!preview || releaseId is null)
            releases = releases.Where(r => db.Games.Any(g => g.Id == gameId && g.ActiveReleaseId == r.Id &&
                g.RetiredAt == null && (preview || g.IsPublished)));
        return await releases.Select(r => new StoredEdition(r.Id, r.NativeJson!)).SingleOrDefaultAsync(ct);
    }

    public async Task<EditionExport?> ExportAsync(string workspaceId, Guid gameId, Guid releaseId,
        CancellationToken ct = default)
    {
        var row = await (from game in reader.Titles(db).AsNoTracking()
                         join release in db.GameReleases.AsNoTracking() on game.Id equals release.GameId
                         where game.Id == gameId && game.WorkspaceId == workspaceId && game.RetiredAt == null &&
                             release.Id == releaseId && release.IsValidated && release.NativeJson != null
                         select new
                         {
                             game.Kind, game.Slug, game.Title, game.Description, game.Work, game.Tags, game.ContentNotes,
                             release.CreatedAt, release.NativeJson,
                             Credit = db.RemixCopies.Where(c => c.GameId == game.Id).Select(c => c.Credit).FirstOrDefault()
                         })
            .SingleOrDefaultAsync(ct);
        return row is not null && PublicationKinds.IsNative(row.Kind) && NativeEdition.Read(row.NativeJson) is { } edition
            ? new EditionExport(row.Kind, row.Slug, row.Title, row.Description, releaseId, row.CreatedAt, row.Work!, row.Tags,
                row.ContentNotes, edition, row.Credit) : null;
    }
}
