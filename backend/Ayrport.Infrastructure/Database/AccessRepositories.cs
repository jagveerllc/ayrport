using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Accounts;

namespace Ayrport.Infrastructure.Database;

public sealed class GameRepository(AyrportDbContext db, ProfileDirectory people, CatalogOptions catalog, TitleReader reader) : IGameRepository
{
    public Task<string?> GetKindAsync(Guid gameId, CancellationToken cancellationToken) =>
        reader.Titles(db).AsNoTracking().Where(g => g.Id == gameId && g.RetiredAt == null)
            .Select(g => g.Kind).SingleOrDefaultAsync(cancellationToken);

    public async Task<GameDetails?> GetAsync(Guid gameId, CancellationToken cancellationToken = default,
        bool current = false)
    {
        // A retired game (its publisher deleted their data) is gone for everyone, its editors included.
        var games = reader.Titles(db).AsNoTracking().Where(g => g.Id == gameId && g.RetiredAt == null);
        var row = await (current ? ProjectCurrent(games) : Project(games)).SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : ToDetails(row);
    }

    public async Task<GameReleaseNotes?> GetActiveReleaseNotesAsync(Guid gameId,
        CancellationToken cancellationToken = default)
    {
        var release = await db.GameReleases.AsNoTracking()
            .Where(r => r.GameId == gameId && db.Games.Any(g => g.Id == gameId && g.ActiveReleaseId == r.Id))
            .Select(r => new { r.Version, r.Notes })
            .SingleOrDefaultAsync(cancellationToken);
        return release is null || (release.Version is null && release.Notes is null)
            ? null
            : new GameReleaseNotes(release.Version, release.Notes);
    }

    public async Task<IReadOnlyList<CatalogCandidate>> ListCatalogCandidatesAsync(string? viewer, CatalogOrder order,
        CatalogCursor? after, int take, CatalogSearch? search = null, CancellationToken cancellationToken = default)
    {
        // The filter is IX_Games_PublicCatalog's (a search filters the scanned rows further); each order's key is
        // computed per game, then the page continues after the cursor's key.
        var games = reader.Titles(db).AsNoTracking()
            .Where(g => g.IsPublished && g.HiddenAt == null && g.RetiredAt == null && g.Audience == GameAudience.Public);
        if (search?.Story is { } story)
        {
            games = games.Where(g => g.Kind == PublicationKinds.Story && g.LiveWork != null);
            if (story.Language is { } language)
                games = games.Where(g => EF.Functions.ILike(g.LiveWork!.Language, language));
            if (story.MinMinutes is { } min) games = games.Where(g => g.LiveWork!.Minutes >= min);
            if (story.MaxMinutes is { } max) games = games.Where(g => g.LiveWork!.Minutes <= max);
            if (story.Narrated is { } narrated) games = games.Where(g => g.LiveWork!.Narrated == narrated);
        }
        else
            games = games.Where(g => g.Kind == PublicationKinds.Game);
        if (search?.Category is { } category)
        {
            // A containment lookup on the indexed JSONB document, before ranking and keyset pagination.
            // A hybrid matches at most once. Never match a historical or pending version of a title.
            var matches = db.GameReleases.InCategory(category);
            games = games.Where(g => matches.Any(r => r.Id == g.ActiveReleaseId && r.GameId == g.Id));
        }
        if (search?.IncludeMature != true)
            games = games.Where(g => g.LiveSuitability == ContentRating.General);
        if (search?.Featured == true)
            games = games.Where(g => g.IsFeatured);
        if (search?.Jam is { } jam)
            games = games.Where(g => db.JamEntries.Any(e => e.JamId == jam && e.GameId == g.Id));
        games = games.Labelled(search?.Labels ?? []);
        if (search?.MobileFriendly == true)
            games = games.Where(g => g.LiveMobileFriendly);
        if (search?.Similar is { } similar)
            games = games.Where(g => g.Id != similar.GameId).Labelled([similar.Label]);
        if (search?.Controller == true)
            games = games.Where(g => g.LiveInputDevices.Contains("gamepad"));
        if (search?.Words is { Count: > 0 } words)
            games = games.Named(words, search.Close,
                catalog.Labels, search.Story is null ? PublicationKinds.Game : PublicationKinds.Story,
                await people.SeenByAsync(viewer, cancellationToken), db.GameReleases);
        var keyed = Keys(games, order, string.Join(' ', search?.Words ?? []));
        if (after is not null)
            keyed = keyed.Where(k => EF.Functions.LessThan(ValueTuple.Create(k.Score, k.At, k.Id),
                ValueTuple.Create(after.Score, after.At, after.Id)));
        var keys = await keyed.OrderByDescending(k => k.Score).ThenByDescending(k => k.At).ThenByDescending(k => k.Id)
            .Take(take).ToListAsync(cancellationToken);
        if (keys.Count == 0) return [];
        var ids = keys.Select(k => k.Id).ToArray();
        var rows = (await Project(games.Where(g => ids.Contains(g.Id)))
            .ToListAsync(cancellationToken)).ToDictionary(row => row.Id);
        // A game that changed between the two reads is skipped; the cursor still continues after its key.
        return keys.Where(k => rows.ContainsKey(k.Id))
            .Select(k => new CatalogCandidate(ToDetails(rows[k.Id]), new CatalogCursor(k.Score, k.At, k.Id)))
            .ToList();
    }

    /// <summary>
    /// Each game's key in <paramref name="order"/>: popular counts the week's distinct signed-in players (their hashed
    /// subjects) and its anonymous plays up to the cap; top counts likes. Ties go to the game published last, then to
    /// the larger id. Recently updated is by the active release's date. Popular games that a search finds come in the
    /// order of how like its words their titles are first.
    /// </summary>
    private IQueryable<CatalogKeyRow> Keys(IQueryable<GameRecord> games, CatalogOrder order, string words)
    {
        var since = order.Since;
        return order.Sort switch
        {
            CatalogSorts.New => games.Select(g => new CatalogKeyRow
            {
                Id = g.Id, Score = 0L, At = g.FirstPublishedAt ?? g.CreatedAt
            }),
            CatalogSorts.Updated => games.Select(g => new CatalogKeyRow
            {
                Id = g.Id, Score = 0L,
                At = db.GameReleases.Where(r => r.Id == g.ActiveReleaseId && r.GameId == g.Id)
                    .Select(r => (DateTimeOffset?)(r.ValidatedAt ?? r.CreatedAt)).FirstOrDefault() ?? g.CreatedAt
            }),
            CatalogSorts.Top => games.Select(g => new CatalogKeyRow
            {
                Id = g.Id, Score = db.GameLikes.LongCount(l => l.GameId == g.Id),
                At = g.FirstPublishedAt ?? g.CreatedAt
            }),
            _ => games.Select(g => new CatalogKeyRow
            {
                Id = g.Id,
                Score = (words == "" ? 0L
                            : (long)(EF.Functions.TrigramsWordSimilarity(words, g.LiveTitle) * 20) * 1_000_000_000L) +
                        db.GameDayPlayers.Where(p => p.GameId == g.Id && p.Day >= since)
                            .Select(p => p.SubjectHash).Distinct().LongCount() +
                        Math.Min(db.GamePlayDays.Where(d => d.GameId == g.Id && d.Day >= since)
                            .Sum(d => (long)(d.Plays - d.SignedInPlays)), (long)CatalogSorts.AnonymousPlaysCap),
                At = g.FirstPublishedAt ?? g.CreatedAt
            })
        };
    }

    private sealed class CatalogKeyRow
    {
        public Guid Id { get; init; }
        public long Score { get; init; }
        public DateTimeOffset At { get; init; }
    }

    /// <summary>
    /// The game as players see it, including validation of its active release.
    /// </summary>
    private IQueryable<GameRow> Project(IQueryable<GameRecord> games) => games.Select(g => new GameRow(
        g.Id, g.WorkspaceId, g.Slug, g.LiveTitle, g.LiveDescription, g.LiveLabels, g.Audience, g.IsPublished,
        g.UpdatedAt, g.HiddenAt != null,
        g.ActiveReleaseId != null && db.GameReleases.Any(r =>
            r.Id == g.ActiveReleaseId && r.GameId == g.Id && r.IsValidated),
        g.LiveControls, g.LiveInputDevices, g.LiveMobileFriendly, g.DisplayMode,
        db.GameReleases.Where(r => r.Id == g.ActiveReleaseId && r.GameId == g.Id)
            .Select(r => (DateTimeOffset?)(r.ValidatedAt ?? r.CreatedAt)).FirstOrDefault(), g.Kind, g.LiveWork,
        g.LiveTags, g.FirstPublishedAt != null,
        new ContentRating(g.LiveSuitability, g.LiveContentNotes), g.LiveSupportUrl, g.LiveColor, g.ActiveReleaseId,
        g.CreatorProduct, g.CreatorSale, g.CreatorTips,
        db.RemixCopies.Where(c => c.GameId == g.Id).Select(c => c.Credit).FirstOrDefault(),
        db.GameReleases.Where(r => r.Id == g.ActiveReleaseId && r.GameId == g.Id && r.IsValidated)
            .Select(r => r.ArtifactJson).FirstOrDefault()));

    /// <summary><see cref="Project"/> with the current details: what editors preview.</summary>
    private IQueryable<GameRow> ProjectCurrent(IQueryable<GameRecord> games) => games.Select(g => new GameRow(
        g.Id, g.WorkspaceId, g.Slug, g.Title, g.Description, g.Labels, g.Audience, g.IsPublished,
        g.UpdatedAt, g.HiddenAt != null,
        g.ActiveReleaseId != null && db.GameReleases.Any(r =>
            r.Id == g.ActiveReleaseId && r.GameId == g.Id && r.IsValidated),
        g.Controls, g.InputDevices, g.MobileFriendly, g.DisplayMode,
        db.GameReleases.Where(r => r.Id == g.ActiveReleaseId && r.GameId == g.Id)
            .Select(r => (DateTimeOffset?)(r.ValidatedAt ?? r.CreatedAt)).FirstOrDefault(), g.Kind, g.Work,
        g.Tags, g.FirstPublishedAt != null,
        new ContentRating(g.Suitability, g.ContentNotes), g.SupportUrl, g.Color, g.ActiveReleaseId,
        g.CreatorProduct, g.CreatorSale, g.CreatorTips,
        db.RemixCopies.Where(c => c.GameId == g.Id).Select(c => c.Credit).FirstOrDefault(),
        db.GameReleases.Where(r => r.Id == g.ActiveReleaseId && r.GameId == g.Id && r.IsValidated)
            .Select(r => r.ArtifactJson).FirstOrDefault()));

    private GameDetails ToDetails(GameRow row) => new(
        new GameSnapshot(row.Id, row.WorkspaceId, row.Audience, row.IsPublished,
            row.HasValidatedRelease, row.IsHidden, row.WasPublic),
        row.Slug, row.Title, row.Description, catalog.Labels.Keep(row.Kind, row.Labels), row.Controls, row.InputDevices, row.MobileFriendly,
        row.DisplayMode, row.ReleasedAt, row.Kind, row.Work, row.Tags, row.Rating,
        row.SupportUrl, Color: row.Color)
        {
            RemixCredit = row.RemixCredit,
            Artifact = ArtifactCard.From(row.ArtifactJson),
            Binding = row.Sale || row.Tips ? new(row.Id, row.Version, row.Product, row.Sale, row.Tips, row.Kind, WorkspaceId: row.WorkspaceId) : null
        };

    private sealed record GameRow(Guid Id, string WorkspaceId, string Slug, string Title,
        string Description, string[] Labels, GameAudience Audience, bool IsPublished, DateTimeOffset UpdatedAt,
        bool IsHidden,
        bool HasValidatedRelease, string Controls, string[] InputDevices,
        bool MobileFriendly, string DisplayMode, DateTimeOffset? ReleasedAt, string Kind, WorkMetadata? Work,
        string[] Tags, bool WasPublic, ContentRating Rating, string SupportUrl, string Color,
        Guid? Version, string? Product, bool Sale, bool Tips, string? RemixCredit, string? ArtifactJson);
}

public sealed class PlayGrantRepository(AyrportDbContext db) : IPlayGrantRepository
{
    public async Task<PersonPlayGrant?> GetAsync(Guid gameId, string subject, CancellationToken cancellationToken = default)
    {
        var row = await db.GamePlayGrants.AsNoTracking()
            .SingleOrDefaultAsync(g => g.GameId == gameId && g.Subject == subject, cancellationToken);
        return row is null ? null : new PersonPlayGrant(row.GameId, row.Subject, row.ExpiresAt);
    }
}
