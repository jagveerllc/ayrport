using Jagveer.Platform.Contracts.Formats;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.GameServices;

/// <summary>One of the achievements defined in the studio.</summary>
public sealed record Achievement(string Id, string Name, string? Description, bool Hidden);

/// <summary>An achievement as the studio sends it, before <see cref="GameAchievements.Normalize"/>.</summary>
public sealed record AchievementInput(string? Id, string? Name, string? Description, bool? Hidden);

public static partial class GameAchievements
{
    /// <summary>Achievements per game.</summary>
    public const int MaxCount = 100;

    public const int MaxNameLength = 60;
    public const int MaxDescriptionLength = 200;

    /// <summary>
    /// What the game page's unlock rates count: the share of the players who played the game in the last 30 UTC days,
    /// today included (signed in, as only they can unlock), who have unlocked it. Within the days a game's players
    /// are kept (<see cref="Plays.PlayStats.PlayerDays"/>).
    /// </summary>
    public const int RateWindowDays = 30;

    /// <summary>An achievement's id: 1 to 32 letters, digits, underscores or hyphens, as a board's key.</summary>
    public static bool IsId(string? id) => id is not null && Id().IsMatch(id);

    /// <summary>
    /// The list as it is stored: names and descriptions cleaned (<see cref="ShownText.Clean"/>, an empty description
    /// stored as none). Null when the list is too long, an id is invalid or repeated, a name is missing, or a name or
    /// description breaks the text rules.
    /// </summary>
    public static IReadOnlyList<Achievement>? Normalize(IReadOnlyList<AchievementInput?>? list)
    {
        if (list is null || list.Count > MaxCount)
            return null;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<Achievement>(list.Count);
        foreach (var item in list)
        {
            if (item is null || !IsId(item.Id) || !ids.Add(item.Id!))
                return null;
            var name = ShownText.Clean(item.Name, MaxNameLength);
            if (name is null)
                return null;
            string? description = null;
            if (!string.IsNullOrWhiteSpace(item.Description) &&
                (description = ShownText.Clean(item.Description, MaxDescriptionLength)) is null)
                return null;
            result.Add(new Achievement(item.Id!, name, description, item.Hidden == true));
        }
        return result;
    }

    public static string Serialize(IReadOnlyList<Achievement> achievements) =>
        JsonSerializer.Serialize(achievements, Json);

    /// <summary>A stored list; none for a game that never had one.</summary>
    public static IReadOnlyList<Achievement> Parse(string? json) =>
        string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<Achievement>>(json, Json) ?? [];

    public static bool SameAs(IReadOnlyList<Achievement> a, IReadOnlyList<Achievement> b) => a.SequenceEqual(b);

    /// <summary>An unlock rate: unlocks over players, at most 1; none without players.</summary>
    public static double? Rate(int unlocks, int players) =>
        players == 0 ? null : Math.Round(Math.Min(1.0, (double)unlocks / players), 4);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,32}\z")]
    private static partial Regex Id();
}

/// <summary>A player's unlock: when it first happened, and whether this request made it.</summary>
public sealed record AchievementUnlockResult(DateTimeOffset UnlockedAt, bool Newly);

/// <summary>A game's published unlocks among its recent players, for the game page's rates.</summary>
public sealed record AchievementRates(int Players, IReadOnlyDictionary<string, int> Unlocks);

/// <summary>How many players unlocked each achievement, in the published and the preview partition (the studio's).</summary>
public sealed record AchievementCounts(int Players, int PreviewPlayers);

public interface IGameAchievementStore
{
    /// <summary>Preview and published play share definitions but record unlocks separately.</summary>
    Task<IReadOnlyList<Achievement>> DefinitionsAsync(Guid gameId, CancellationToken ct = default);

    /// <summary>Unlocks the achievement for the player once; later unlocks answer the first one's time.</summary>
    Task<AchievementUnlockResult> UnlockAsync(Guid gameId, bool preview, string subject, string achievement,
        DateTimeOffset now, CancellationToken ct = default);

    /// <summary>The player's unlocks in the partition, by achievement id.</summary>
    Task<IReadOnlyDictionary<string, DateTimeOffset>> UnlockedAsync(Guid gameId, bool preview, string subject,
        CancellationToken ct = default);

    /// <summary>
    /// The game's signed-in players on <paramref name="since"/> or later and, by achievement id, how many of them
    /// unlocked it in the published game (whenever they did).
    /// </summary>
    Task<AchievementRates> RatesAsync(Guid gameId, DateOnly since, CancellationToken ct = default);

    /// <summary>Every unlock of the game by achievement id, in both partitions: what the studio shows.</summary>
    Task<IReadOnlyDictionary<string, AchievementCounts>> CountsAsync(Guid gameId, CancellationToken ct = default);
}

/// <summary><c>unlockAchievement</c>: what the player unlocked, and whether this call unlocked it.</summary>
public sealed record AchievementUnlockView(string Id, string Name, DateTimeOffset UnlockedAt, bool NewlyUnlocked);

/// <summary>One of the game's achievements for the player (<c>listAchievements</c>).</summary>
public sealed record AchievementView(string Id, string Name, string? Description, bool Hidden, bool Unlocked,
    DateTimeOffset? UnlockedAt);

/// <summary><c>listAchievements</c>: every achievement in the studio's order, and how many the player unlocked.</summary>
public sealed record AchievementListView(IReadOnlyList<AchievementView> Achievements, int Unlocked, int Total);

/// <summary>
/// <c>unlockAchievement</c>: unlocks one of the game's achievements for the player. An id the game's achievements
/// don't have is 404 <c>unknown-achievement</c>.
/// </summary>
public sealed record UnlockAchievementCommand(GameServiceCaller Caller, string Achievement)
    : IRequest<AchievementUnlockView>;

public sealed class UnlockAchievementCommandHandler(IGameAchievementStore store, TimeProvider clock)
    : IRequestHandler<UnlockAchievementCommand, AchievementUnlockView>
{
    public async Task<AchievementUnlockView> Handle(UnlockAchievementCommand request,
        CancellationToken cancellationToken)
    {
        var caller = request.Caller;
        var achievement = (await store.DefinitionsAsync(caller.GameId, cancellationToken))
            .FirstOrDefault(a => a.Id == request.Achievement)
            ?? throw new GameServiceException(404, "unknown-achievement", "The game has no such achievement.");
        var unlock = await store.UnlockAsync(caller.GameId, caller.Preview, caller.Subject, achievement.Id,
            clock.GetUtcNow(), cancellationToken);
        return new AchievementUnlockView(achievement.Id, achievement.Name, unlock.UnlockedAt, unlock.Newly);
    }
}

/// <summary><c>listAchievements</c>: the game's achievements with the player's unlocks.</summary>
public sealed record ListAchievementsQuery(GameServiceCaller Caller) : IRequest<AchievementListView>;

public sealed class ListAchievementsQueryHandler(IGameAchievementStore store)
    : IRequestHandler<ListAchievementsQuery, AchievementListView>
{
    public async Task<AchievementListView> Handle(ListAchievementsQuery request, CancellationToken cancellationToken)
    {
        var caller = request.Caller;
        var definitions = await store.DefinitionsAsync(caller.GameId, cancellationToken);
        var unlocked = await store.UnlockedAsync(caller.GameId, caller.Preview, caller.Subject, cancellationToken);
        var list = definitions.Select(a => unlocked.TryGetValue(a.Id, out var at)
                ? new AchievementView(a.Id, a.Name, a.Description, a.Hidden, true, at)
                : new AchievementView(a.Id, a.Name, a.Description, a.Hidden, false, null))
            .ToList();
        return new AchievementListView(list, list.Count(a => a.Unlocked), list.Count);
    }
}

/// <summary>
/// An achievement on the game page. A hidden one appears only to a player who unlocked it; <see cref="Rate"/> is the
/// share of recent players who have it (none while the game has none).
/// </summary>
public sealed record GameAchievementView(string Id, string Name, string? Description, bool Hidden, double? Rate,
    DateTimeOffset? UnlockedAt);

/// <summary>
/// <c>GET /api/games/{gameId}/achievements</c>: the game's achievements for its page. <see cref="Unlocked"/> is the
/// caller's count (none when signed out); <see cref="HiddenLocked"/> counts the hidden ones they haven't unlocked,
/// which are left out.
/// </summary>
public sealed record GameAchievementsView(int Total, int? Unlocked, int Players, int WindowDays, int HiddenLocked,
    IReadOnlyList<GameAchievementView> Achievements);

public sealed record ListGameAchievementsQuery(string? Subject, Guid GameId) : IRequest<GameAchievementsView?>;

public sealed class ListGameAchievementsQueryHandler(GameReadService access, IGameAchievementStore store,
    TimeProvider clock)
    : IRequestHandler<ListGameAchievementsQuery, GameAchievementsView?>
{
    public async Task<GameAchievementsView?> Handle(ListGameAchievementsQuery request,
        CancellationToken cancellationToken)
    {
        if ((await access.ReadAsync(request.GameId, request.Subject, preview: false,
                cancellationToken)).Game is null)
            return null;
        var definitions = await store.DefinitionsAsync(request.GameId, cancellationToken);
        if (definitions.Count == 0)
            return new GameAchievementsView(0, request.Subject is null ? null : 0, 0,
                GameAchievements.RateWindowDays, 0, []);
        var mine = request.Subject is null
            ? new Dictionary<string, DateTimeOffset>()
            : await store.UnlockedAsync(request.GameId, preview: false, request.Subject, cancellationToken);
        var since = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(1 - GameAchievements.RateWindowDays);
        var rates = await store.RatesAsync(request.GameId, since, cancellationToken);
        var shown = new List<GameAchievementView>(definitions.Count);
        var hiddenLocked = 0;
        foreach (var a in definitions)
        {
            DateTimeOffset? at = mine.TryGetValue(a.Id, out var unlockedAt) ? unlockedAt : null;
            if (a.Hidden && at is null)
            {
                hiddenLocked++;
                continue;
            }
            shown.Add(new GameAchievementView(a.Id, a.Name, a.Description, a.Hidden,
                GameAchievements.Rate(rates.Unlocks.GetValueOrDefault(a.Id), rates.Players), at));
        }
        return new GameAchievementsView(definitions.Count,
            request.Subject is null ? null : definitions.Count(a => mine.ContainsKey(a.Id)), rates.Players,
            GameAchievements.RateWindowDays, hiddenLocked, shown);
    }
}

/// <summary>One of the game's achievements in the studio, with how many players unlocked it.</summary>
public sealed record StudioAchievementView(string Id, string Name, string? Description, bool Hidden, int Players,
    int PreviewPlayers);

/// <summary>The current achievements and unlock counts in both play partitions.</summary>
public sealed record StudioAchievementsView(IReadOnlyList<StudioAchievementView> Achievements)
{
    public static async Task<StudioAchievementsView> OfAsync(IEditableGame game, IGameAchievementStore store,
        CancellationToken ct)
    {
        var counts = await store.CountsAsync(game.Id, ct);
        return new StudioAchievementsView(GameAchievements.Parse(game.AchievementsJson).Select(View).ToList());

        StudioAchievementView View(Achievement a)
        {
            var count = counts.GetValueOrDefault(a.Id) ?? new AchievementCounts(0, 0);
            return new StudioAchievementView(a.Id, a.Name, a.Description, a.Hidden, count.Players,
                count.PreviewPlayers);
        }
    }
}

public sealed record GetStudioAchievementsQuery(string? Subject, string WorkspaceId, Guid GameId)
    : IRequest<StudioResult<StudioAchievementsView>>;

public sealed class GetStudioAchievementsQueryHandler(IStudioGameStore games, IWorkspaceMemberships memberships,
    IGameAchievementStore store) : IRequestHandler<GetStudioAchievementsQuery, StudioResult<StudioAchievementsView>>
{
    public async Task<StudioResult<StudioAchievementsView>> Handle(GetStudioAchievementsQuery request,
        CancellationToken cancellationToken)
    {
        var game = await games.FindAsync(request.GameId, edit: false, cancellationToken);
        if (game is null || game.WorkspaceId != request.WorkspaceId ||
            !await StudioAccess.IsEditorAsync(memberships, game.WorkspaceId, request.Subject, cancellationToken))
            return StudioOutcome.NotFound;
        return StudioResult<StudioAchievementsView>.Ok(
            await StudioAchievementsView.OfAsync(game, store, cancellationToken));
    }
}

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/games/{gameId}/achievements</c>: an editor of a workspace that may publish
/// replaces the game's achievements (the whole list, in order). Changes are live with the new metadata revision.
/// </summary>
public sealed record SaveAchievementsCommand(string? Subject, string WorkspaceId, Guid GameId,
    IReadOnlyList<AchievementInput?>? Achievements, bool DraftOnly = false, string? StateToken = null)
    : IRequest<StudioResult<StudioAchievementsView>>;

public sealed class SaveAchievementsCommandValidator : AbstractValidator<SaveAchievementsCommand>
{
    public SaveAchievementsCommandValidator() =>
        RuleFor(x => x.Achievements).Must(list => GameAchievements.Normalize(list) is not null)
            .WithMessage(
                "Give each achievement an id of letters, digits, - and _, and a name and description of one line.");
}

public sealed class SaveAchievementsCommandHandler(
    IStudioGameStore games, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IGameLiveDetails live, IGameAchievementStore store, IUnitOfWork unitOfWork,
    TimeProvider clock)
    : IRequestHandler<SaveAchievementsCommand, StudioResult<StudioAchievementsView>>
{
    public async Task<StudioResult<StudioAchievementsView>> Handle(SaveAchievementsCommand request,
        CancellationToken cancellationToken)
    {
        var game = await games.FindAsync(request.GameId, edit: true, cancellationToken);
        if (game is null || game.WorkspaceId != request.WorkspaceId)
            return StudioOutcome.NotFound;
        var decision = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, game.WorkspaceId,
            request.Subject, cancellationToken);
        if (decision != AccessDecision.Allowed)
            return StudioAccess.Refusal(decision);
        if (game.IsHidden)
            return StudioOutcome.Hidden;
        // The tracked game's concurrency check covers publication between this check and save.
        if (request.DraftOnly && game.IsPublished)
            return StudioOutcome.PublishedGameEditForbidden;

        if (request.StateToken != null && request.StateToken != GameExpectation.From(game).Token(game.Id))
            return StudioOutcome.Conflict;
        var achievements = GameAchievements.Normalize(request.Achievements)!;
        if (!GameAchievements.SameAs(achievements, GameAchievements.Parse(game.AchievementsJson)))
        {
            game.AchievementsJson = achievements.Count == 0 ? null : GameAchievements.Serialize(achievements);
            game.MetadataRevision++;
            game.UpdatedAt = clock.GetUtcNow();
            await live.GoLiveAsync(game.Id, cancellationToken);
            if (!(await unitOfWork.SaveAsync(SaveConflict.Concurrency, cancellationToken)).IsSaved)
                return StudioOutcome.Conflict;
        }
        return StudioResult<StudioAchievementsView>.Ok(
            await StudioAchievementsView.OfAsync(game, store, cancellationToken));
    }
}
