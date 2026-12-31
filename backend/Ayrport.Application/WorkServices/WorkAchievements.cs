using Jagveer.Platform.Contracts.Formats;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.WorkServices;

/// <summary>One of the achievements defined in the studio.</summary>
public sealed record Achievement(string Id, string Name, string? Description, bool Hidden);

/// <summary>An achievement as the studio sends it, before <see cref="WorkAchievements.Normalize"/>.</summary>
public sealed record AchievementInput(string? Id, string? Name, string? Description, bool? Hidden);

public static partial class WorkAchievements
{
    /// <summary>Achievements per work.</summary>
    public const int MaxCount = 100;

    public const int MaxNameLength = 60;
    public const int MaxDescriptionLength = 200;

    /// <summary>
    /// What the work page's unlock rates count: the share of the players who played the work in the last 30 UTC days,
    /// today included (signed in, as only they can unlock), who have unlocked it. Within the days a work's players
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

    /// <summary>A stored list; none for a work that never had one.</summary>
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

/// <summary>A work's published unlocks among its recent players, for the work page's rates.</summary>
public sealed record AchievementRates(int Players, IReadOnlyDictionary<string, int> Unlocks);

/// <summary>How many players unlocked each achievement, in the published and the preview partition (the studio's).</summary>
public sealed record AchievementCounts(int Players, int PreviewPlayers);

public interface IWorkAchievementStore
{
    /// <summary>Preview and published play share definitions but record unlocks separately.</summary>
    Task<IReadOnlyList<Achievement>> DefinitionsAsync(Guid workId, CancellationToken ct = default);

    /// <summary>Unlocks the achievement for the player once; later unlocks answer the first one's time.</summary>
    Task<AchievementUnlockResult> UnlockAsync(Guid workId, bool preview, string subject, string achievement,
        DateTimeOffset now, CancellationToken ct = default);

    /// <summary>The player's unlocks in the partition, by achievement id.</summary>
    Task<IReadOnlyDictionary<string, DateTimeOffset>> UnlockedAsync(Guid workId, bool preview, string subject,
        CancellationToken ct = default);

    /// <summary>
    /// The work's signed-in players on <paramref name="since"/> or later and, by achievement id, how many of them
    /// unlocked it in the published work (whenever they did).
    /// </summary>
    Task<AchievementRates> RatesAsync(Guid workId, DateOnly since, CancellationToken ct = default);

    /// <summary>Every unlock of the work by achievement id, in both partitions: what the studio shows.</summary>
    Task<IReadOnlyDictionary<string, AchievementCounts>> CountsAsync(Guid workId, CancellationToken ct = default);
}

/// <summary><c>unlockAchievement</c>: what the player unlocked, and whether this call unlocked it.</summary>
public sealed record AchievementUnlockView(string Id, string Name, DateTimeOffset UnlockedAt, bool NewlyUnlocked);

/// <summary>One of the work's achievements for the player (<c>listAchievements</c>).</summary>
public sealed record AchievementView(string Id, string Name, string? Description, bool Hidden, bool Unlocked,
    DateTimeOffset? UnlockedAt);

/// <summary><c>listAchievements</c>: every achievement in the studio's order, and how many the player unlocked.</summary>
public sealed record AchievementListView(IReadOnlyList<AchievementView> Achievements, int Unlocked, int Total);

/// <summary>
/// <c>unlockAchievement</c>: unlocks one of the work's achievements for the player. An id the work's achievements
/// don't have is 404 <c>unknown-achievement</c>.
/// </summary>
public sealed record UnlockAchievementCommand(WorkServiceCaller Caller, string Achievement)
    : IRequest<AchievementUnlockView>;

public sealed class UnlockAchievementCommandHandler(IWorkAchievementStore store, TimeProvider clock)
    : IRequestHandler<UnlockAchievementCommand, AchievementUnlockView>
{
    public async Task<AchievementUnlockView> Handle(UnlockAchievementCommand request,
        CancellationToken cancellationToken)
    {
        var caller = request.Caller;
        var achievement = (await store.DefinitionsAsync(caller.WorkId, cancellationToken))
            .FirstOrDefault(a => a.Id == request.Achievement)
            ?? throw new WorkServiceException(404, "unknown-achievement", "The game has no such achievement.");
        var unlock = await store.UnlockAsync(caller.WorkId, caller.Preview, caller.Subject, achievement.Id,
            clock.GetUtcNow(), cancellationToken);
        return new AchievementUnlockView(achievement.Id, achievement.Name, unlock.UnlockedAt, unlock.Newly);
    }
}

/// <summary><c>listAchievements</c>: the work's achievements with the player's unlocks.</summary>
public sealed record ListAchievementsQuery(WorkServiceCaller Caller) : IRequest<AchievementListView>;

public sealed class ListAchievementsQueryHandler(IWorkAchievementStore store)
    : IRequestHandler<ListAchievementsQuery, AchievementListView>
{
    public async Task<AchievementListView> Handle(ListAchievementsQuery request, CancellationToken cancellationToken)
    {
        var caller = request.Caller;
        var definitions = await store.DefinitionsAsync(caller.WorkId, cancellationToken);
        var unlocked = await store.UnlockedAsync(caller.WorkId, caller.Preview, caller.Subject, cancellationToken);
        var list = definitions.Select(a => unlocked.TryGetValue(a.Id, out var at)
                ? new AchievementView(a.Id, a.Name, a.Description, a.Hidden, true, at)
                : new AchievementView(a.Id, a.Name, a.Description, a.Hidden, false, null))
            .ToList();
        return new AchievementListView(list, list.Count(a => a.Unlocked), list.Count);
    }
}

/// <summary>
/// An achievement on the work page. A hidden one appears only to a player who unlocked it; <see cref="Rate"/> is the
/// share of recent players who have it (none while the work has none).
/// </summary>
public sealed record WorkAchievementView(string Id, string Name, string? Description, bool Hidden, double? Rate,
    DateTimeOffset? UnlockedAt);

/// <summary>
/// <c>GET /api/works/{workId}/achievements</c>: the work's achievements for its page. <see cref="Unlocked"/> is the
/// caller's count (none when signed out); <see cref="HiddenLocked"/> counts the hidden ones they haven't unlocked,
/// which are left out.
/// </summary>
public sealed record WorkAchievementsView(int Total, int? Unlocked, int Players, int WindowDays, int HiddenLocked,
    IReadOnlyList<WorkAchievementView> Achievements);

public sealed record ListWorkAchievementsQuery(string? Subject, Guid WorkId) : IRequest<WorkAchievementsView?>;

public sealed class ListWorkAchievementsQueryHandler(WorkReadService access, IWorkAchievementStore store,
    TimeProvider clock)
    : IRequestHandler<ListWorkAchievementsQuery, WorkAchievementsView?>
{
    public async Task<WorkAchievementsView?> Handle(ListWorkAchievementsQuery request,
        CancellationToken cancellationToken)
    {
        if ((await access.ReadAsync(request.WorkId, request.Subject, preview: false,
                cancellationToken)).Work is null)
            return null;
        var definitions = await store.DefinitionsAsync(request.WorkId, cancellationToken);
        if (definitions.Count == 0)
            return new WorkAchievementsView(0, request.Subject is null ? null : 0, 0,
                WorkAchievements.RateWindowDays, 0, []);
        var mine = request.Subject is null
            ? new Dictionary<string, DateTimeOffset>()
            : await store.UnlockedAsync(request.WorkId, preview: false, request.Subject, cancellationToken);
        var since = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(1 - WorkAchievements.RateWindowDays);
        var rates = await store.RatesAsync(request.WorkId, since, cancellationToken);
        var shown = new List<WorkAchievementView>(definitions.Count);
        var hiddenLocked = 0;
        foreach (var a in definitions)
        {
            DateTimeOffset? at = mine.TryGetValue(a.Id, out var unlockedAt) ? unlockedAt : null;
            if (a.Hidden && at is null)
            {
                hiddenLocked++;
                continue;
            }
            shown.Add(new WorkAchievementView(a.Id, a.Name, a.Description, a.Hidden,
                WorkAchievements.Rate(rates.Unlocks.GetValueOrDefault(a.Id), rates.Players), at));
        }
        return new WorkAchievementsView(definitions.Count,
            request.Subject is null ? null : definitions.Count(a => mine.ContainsKey(a.Id)), rates.Players,
            WorkAchievements.RateWindowDays, hiddenLocked, shown);
    }
}

/// <summary>One of the work's achievements in the studio, with how many players unlocked it.</summary>
public sealed record StudioAchievementView(string Id, string Name, string? Description, bool Hidden, int Players,
    int PreviewPlayers);

/// <summary>The current achievements and unlock counts in both play partitions.</summary>
public sealed record StudioAchievementsView(IReadOnlyList<StudioAchievementView> Achievements)
{
    public static async Task<StudioAchievementsView> OfAsync(IEditableWork work, IWorkAchievementStore store,
        CancellationToken ct)
    {
        var counts = await store.CountsAsync(work.Id, ct);
        return new StudioAchievementsView(WorkAchievements.Parse(work.AchievementsJson).Select(View).ToList());

        StudioAchievementView View(Achievement a)
        {
            var count = counts.GetValueOrDefault(a.Id) ?? new AchievementCounts(0, 0);
            return new StudioAchievementView(a.Id, a.Name, a.Description, a.Hidden, count.Players,
                count.PreviewPlayers);
        }
    }
}

public sealed record GetStudioAchievementsQuery(string? Subject, string WorkspaceId, Guid WorkId)
    : IRequest<StudioResult<StudioAchievementsView>>;

public sealed class GetStudioAchievementsQueryHandler(IStudioWorkStore works, IWorkspaceMemberships memberships,
    IWorkAchievementStore store) : IRequestHandler<GetStudioAchievementsQuery, StudioResult<StudioAchievementsView>>
{
    public async Task<StudioResult<StudioAchievementsView>> Handle(GetStudioAchievementsQuery request,
        CancellationToken cancellationToken)
    {
        var work = await works.FindAsync(request.WorkId, edit: false, cancellationToken);
        if (work is null || work.WorkspaceId != request.WorkspaceId ||
            !await StudioAccess.IsEditorAsync(memberships, work.WorkspaceId, request.Subject, cancellationToken))
            return StudioOutcome.NotFound;
        return StudioResult<StudioAchievementsView>.Ok(
            await StudioAchievementsView.OfAsync(work, store, cancellationToken));
    }
}

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/works/{workId}/achievements</c>: an editor of a workspace that may publish
/// replaces the work's achievements (the whole list, in order). Changes are live with the new metadata revision.
/// </summary>
public sealed record SaveAchievementsCommand(string? Subject, string WorkspaceId, Guid WorkId,
    IReadOnlyList<AchievementInput?>? Achievements, bool DraftOnly = false, string? StateToken = null)
    : IRequest<StudioResult<StudioAchievementsView>>;

public sealed class SaveAchievementsCommandValidator : AbstractValidator<SaveAchievementsCommand>
{
    public SaveAchievementsCommandValidator() =>
        RuleFor(x => x.Achievements).Must(list => WorkAchievements.Normalize(list) is not null)
            .WithMessage(
                "Give each achievement an id of letters, digits, - and _, and a name and description of one line.");
}

public sealed class SaveAchievementsCommandHandler(
    IStudioWorkStore works, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IWorkLiveDetails live, IWorkAchievementStore store, IUnitOfWork unitOfWork,
    TimeProvider clock)
    : IRequestHandler<SaveAchievementsCommand, StudioResult<StudioAchievementsView>>
{
    public async Task<StudioResult<StudioAchievementsView>> Handle(SaveAchievementsCommand request,
        CancellationToken cancellationToken)
    {
        var work = await works.FindAsync(request.WorkId, edit: true, cancellationToken);
        if (work is null || work.WorkspaceId != request.WorkspaceId)
            return StudioOutcome.NotFound;
        var decision = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, work.WorkspaceId,
            request.Subject, cancellationToken);
        if (decision != AccessDecision.Allowed)
            return StudioAccess.Refusal(decision);
        if (work.IsHidden)
            return StudioOutcome.Hidden;
        // The tracked work's concurrency check covers publication between this check and save.
        if (request.DraftOnly && work.IsPublished)
            return StudioOutcome.PublishedWorkEditForbidden;

        if (request.StateToken != null && request.StateToken != WorkExpectation.From(work).Token(work.Id))
            return StudioOutcome.Conflict;
        var achievements = WorkAchievements.Normalize(request.Achievements)!;
        if (!WorkAchievements.SameAs(achievements, WorkAchievements.Parse(work.AchievementsJson)))
        {
            work.AchievementsJson = achievements.Count == 0 ? null : WorkAchievements.Serialize(achievements);
            work.MetadataRevision++;
            work.UpdatedAt = clock.GetUtcNow();
            await live.GoLiveAsync(work.Id, cancellationToken);
            if (!(await unitOfWork.SaveAsync(SaveConflict.Concurrency, cancellationToken)).IsSaved)
                return StudioOutcome.Conflict;
        }
        return StudioResult<StudioAchievementsView>.Ok(
            await StudioAchievementsView.OfAsync(work, store, cancellationToken));
    }
}
