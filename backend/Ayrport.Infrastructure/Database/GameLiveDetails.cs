using Ayrport.Application.Publishing;
using Ayrport.Domain.Media;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Puts a game's current details live (<see cref="IGameLiveDetails"/>): the game row's live columns and every image's
/// live state, on the request's tracked rows, so they are saved with its other changes.
/// </summary>
public sealed class GameLiveDetails(AyrportDbContext db) : IGameLiveDetails
{
    public async Task GoLiveAsync(Guid gameId, CancellationToken ct = default) =>
        await CopyAsync(db, await db.Games.SingleAsync(g => g.Id == gameId, ct), ct);

    /// <summary>
    /// Copies <paramref name="game"/>'s details and its images' current state to what players see. The game and the
    /// images are tracked (an image the request changed keeps its change: the query returns the tracked row).
    /// </summary>
    internal static async Task CopyAsync(AyrportDbContext db, GameRecord game, CancellationToken ct)
    {
        game.GoLive(!PublicationKinds.IsNative(game.Kind) ? null : NativeEdition.Read(await db.GameReleases
            .Where(r => r.Id == game.ActiveReleaseId).Select(r => r.NativeJson).SingleOrDefaultAsync(ct)));
        foreach (var media in await db.GameMedia.Where(m => m.GameId == game.Id).ToListAsync(ct))
        {
            var visible = !PublicationKinds.IsNative(game.Kind) && media.DeletedAt == null && media.Status == GameMediaStatus.Ready;
            media.IsLive = visible;
            if (!visible) continue;
            media.LiveKind = media.Kind;
            media.LivePosition = media.Position;
            media.LiveAltText = media.AltText;
            media.LiveCaption = media.Caption;
        }
    }

    /// <summary>Keep player-facing details in sync with the new revision in the same transaction.</summary>
    internal static async Task RefreshListingAsync(AyrportDbContext db, GameRecord game, DateTimeOffset now,
        CancellationToken ct)
    {
        // Native media uploads are private assets. Only choosing an edition changes public images.
        if (PublicationKinds.IsNative(game.Kind))
        {
            game.UpdatedAt = now > game.UpdatedAt.AddTicks(10) ? now : game.UpdatedAt.AddTicks(10);
            return;
        }
        game.MetadataRevision++;
        game.UpdatedAt = now;
        await CopyAsync(db, game, ct);
    }
}
