using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.WorkServices;

public static class WorkAchievements
{
    /// <summary>
    /// What the unlock rates on a title's page count: the share of the players who played it in the last 30 UTC days,
    /// today included (signed in, as only they can unlock), who have unlocked it. Within the days a title's players
    /// are kept (<see cref="Plays.PlayStats.PlayerDays"/>).
    /// </summary>
    public const int RateWindowDays = 30;

    /// <summary>An unlock rate: unlocks over players, at most 1; none without players.</summary>
    public static double? Rate(int unlocks, int players) =>
        players == 0 ? null : Math.Round(Math.Min(1.0, (double)unlocks / players), 4);
}

/// <param name="New">True only in the answer to the request that unlocked it.</param>
public sealed record UnlockedAchievement(string Id, DateTimeOffset UnlockedAt, bool New);

/// <param name="UnlockedAt">Null while it is locked.</param>
public sealed record AchievementState(string Id, DateTimeOffset? UnlockedAt);

public sealed record AchievementStates(IReadOnlyList<AchievementState> Achievements);

/// <summary>A title's unlocks among its recent players, for the rates on its page.</summary>
public sealed record AchievementRates(int Players, IReadOnlyDictionary<string, int> Unlocks);

/// <summary>How many unlocked an achievement: players, and makers who tested.</summary>
public sealed record AchievementCounts(int Players, int TestPlayers);

/// <summary>Who unlocked what. Which achievements there are says the version's file.</summary>
public interface IWorkAchievementStore
{
    /// <summary>Unlocks the achievement for the player once; later unlocks answer the first one's time.</summary>
    Task<UnlockedAchievement> UnlockAsync(WorkServiceCaller caller, string achievement, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>The player's unlocks by achievement.</summary>
    Task<IReadOnlyDictionary<string, DateTimeOffset>> UnlockedAsync(WorkServiceCaller caller, CancellationToken ct = default);

    /// <summary>
    /// The title's signed-in players on <paramref name="since"/> or later and, by achievement, how many of them
    /// unlocked it, whenever they did. Tests don't count.
    /// </summary>
    Task<AchievementRates> RatesAsync(Guid workId, DateOnly since, CancellationToken ct = default);

    Task<IReadOnlyDictionary<string, AchievementCounts>> CountsAsync(Guid workId, CancellationToken ct = default);
}

public sealed record UnlockAchievementCommand(WorkServiceCaller Caller, string Achievement) : IRequest<UnlockedAchievement>;

/// <param name="Achievements">All that the running version has, in the order of its file.</param>
public sealed record ListAchievementsQuery(WorkServiceCaller Caller, IReadOnlyList<string> Achievements) : IRequest<AchievementStates>;

public sealed class WorkAchievementsHandler(IWorkAchievementStore store, TimeProvider clock)
    : IRequestHandler<UnlockAchievementCommand, UnlockedAchievement>, IRequestHandler<ListAchievementsQuery, AchievementStates>
{
    public Task<UnlockedAchievement> Handle(UnlockAchievementCommand request, CancellationToken ct) =>
        store.UnlockAsync(request.Caller, request.Achievement, clock.GetUtcNow(), ct);

    public async Task<AchievementStates> Handle(ListAchievementsQuery request, CancellationToken ct)
    {
        var unlocked = await store.UnlockedAsync(request.Caller, ct);
        return new([.. request.Achievements.Select(id => new AchievementState(id, unlocked.TryGetValue(id, out var at) ? at : null))]);
    }
}

/// <summary>
/// An achievement on the title's page. A hidden one appears only to a player who unlocked it; <see cref="Rate"/> is the
/// share of recent players who have it (none while the title has none).
/// </summary>
public sealed record WorkAchievementView(string Id, string Title, string Description, bool Hidden, double? Rate,
    DateTimeOffset? UnlockedAt);

/// <summary>
/// <c>GET /api/works/{workId}/achievements</c>: the active version's achievements for the title's page. <see cref="Unlocked"/> is the
/// caller's count (none when signed out); <see cref="HiddenLocked"/> counts the hidden ones they haven't unlocked,
/// which are left out.
/// </summary>
public sealed record WorkAchievementsView(int Total, int? Unlocked, int Players, int WindowDays, int HiddenLocked,
    IReadOnlyList<WorkAchievementView> Achievements);

public sealed record ListWorkAchievementsQuery(string? Subject, Guid WorkId) : IRequest<WorkAchievementsView?>;

public sealed class ListWorkAchievementsQueryHandler(WorkReadService access, IWorkRepository works, IWorkAchievementStore store,
    TimeProvider clock)
    : IRequestHandler<ListWorkAchievementsQuery, WorkAchievementsView?>
{
    public async Task<WorkAchievementsView?> Handle(ListWorkAchievementsQuery request, CancellationToken cancellationToken)
    {
        if ((await access.ReadAsync(request.WorkId, request.Subject, preview: false, cancellationToken)).Work is null)
            return null;
        if (await works.GetActiveAsync(request.WorkId, cancellationToken) is not { Contents.Achievements: { Count: > 0 } defined })
            return new WorkAchievementsView(0, request.Subject is null ? null : 0, 0, WorkAchievements.RateWindowDays, 0, []);
        var mine = request.Subject is null
            ? new Dictionary<string, DateTimeOffset>()
            : await store.UnlockedAsync(new WorkServiceCaller(request.WorkId, request.Subject, Test: false), cancellationToken);
        var since = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(1 - WorkAchievements.RateWindowDays);
        var rates = await store.RatesAsync(request.WorkId, since, cancellationToken);
        var shown = defined.Where(one => !one.Hidden || mine.ContainsKey(one.Id)).ToArray();
        return new WorkAchievementsView(defined.Count,
            request.Subject is null ? null : defined.Count(one => mine.ContainsKey(one.Id)), rates.Players,
            WorkAchievements.RateWindowDays, defined.Count - shown.Length,
            [.. shown.Select(one => new WorkAchievementView(one.Id, one.Title, one.Description, one.Hidden,
                WorkAchievements.Rate(rates.Unlocks.GetValueOrDefault(one.Id), rates.Players),
                mine.TryGetValue(one.Id, out var at) ? at : null))]);
    }
}

/// <summary>One of a version's achievements in Studio, with how many unlocked it.</summary>
public sealed record StudioAchievementView(string Id, string Title, string Description, bool Hidden, int Players, int TestPlayers);

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/works/{workId}/achievements</c>: those of a version, for editors. Without one, of the active or
/// else the newest.
/// </summary>
public sealed record ListStudioAchievementsQuery(string? Subject, string WorkspaceId, Guid WorkId, Guid? ReleaseId = null)
    : IRequest<StudioResult<IReadOnlyList<StudioAchievementView>>>;

public sealed class ListStudioAchievementsQueryHandler(IStudioWorkStore works, IWorkReleaseStore releases,
    IWorkspaceMemberships memberships, IWorkAchievementStore store)
    : IRequestHandler<ListStudioAchievementsQuery, StudioResult<IReadOnlyList<StudioAchievementView>>>
{
    public async Task<StudioResult<IReadOnlyList<StudioAchievementView>>> Handle(ListStudioAchievementsQuery request,
        CancellationToken cancellationToken)
    {
        if (await StudioViewers.FindAsync(works, memberships, request.Subject, request.WorkspaceId, request.WorkId, edit: false,
                cancellationToken) is not { } work) return StudioOutcome.NotFound;
        var version = await StudioViewers.VersionAsync(releases, work, request.ReleaseId, cancellationToken);
        if (version is null && request.ReleaseId is not null) return StudioOutcome.ReleaseNotFound;
        var defined = version?.Contents?.Achievements ?? [];
        var counts = await store.CountsAsync(request.WorkId, cancellationToken);
        return StudioResult<IReadOnlyList<StudioAchievementView>>.Ok([.. defined.Select(one => new StudioAchievementView(one.Id,
            one.Title, one.Description, one.Hidden, counts.GetValueOrDefault(one.Id)?.Players ?? 0,
            counts.GetValueOrDefault(one.Id)?.TestPlayers ?? 0))]);
    }
}
