using System.Security.Cryptography;
using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Jams;

/// <summary>Where a jam is, by its three dates.</summary>
public static class JamPhases
{
    public const string Upcoming = "upcoming";

    /// <summary>It takes entries.</summary>
    public const string Open = "open";
    public const string Voting = "voting";
    public const string Over = "over";
}

/// <summary>A game jam: a theme, a time to make a game for it, and a time to vote. Operators run them.</summary>
public sealed record Jam(Guid Id, string Title, string Theme, string Description, DateTimeOffset StartsAt,
    DateTimeOffset EndsAt, DateTimeOffset VotingEndsAt)
{
    public const int MaxEntries = 200;

    /// <summary>For one person in one jam.</summary>
    public const int MaxVotes = 3;

    public string PhaseAt(DateTimeOffset now) => now < StartsAt ? JamPhases.Upcoming
        : now < EndsAt ? JamPhases.Open
        : now < VotingEndsAt ? JamPhases.Voting : JamPhases.Over;
}

public sealed record StoredEntry(Guid GameId, string WorkspaceId, int Votes);

public enum EntryChange { Done, Full }

public interface IJamStore
{
    /// <summary>The latest jams, each with the number of its entries that are public now.</summary>
    Task<IReadOnlyList<(Jam Jam, int Entries)>> ListAsync(int take, CancellationToken ct = default);

    Task<Jam?> FindAsync(Guid id, CancellationToken ct = default);

    /// <summary>Creates the jam, or replaces the one with its id.</summary>
    Task SaveAsync(Jam jam, CancellationToken ct = default);

    /// <summary>Deletes the jam with its entries and votes.</summary>
    Task<bool> DeleteAsync(Guid id, CancellationToken ct = default);

    Task<IReadOnlyList<StoredEntry>> EntriesAsync(Guid id, CancellationToken ct = default);

    /// <summary>Enters the game in place of the workspace's earlier entry.</summary>
    Task<EntryChange> EnterAsync(Guid id, Guid gameId, string workspaceId, DateTimeOffset at, CancellationToken ct = default);

    Task LeaveAsync(Guid id, Guid gameId, CancellationToken ct = default);

    /// <summary>The entries that the person voted for.</summary>
    Task<IReadOnlyList<Guid>> VotesAsync(Guid id, string subject, CancellationToken ct = default);

    /// <summary>Adds or takes back a vote (both idempotent). False when the person has no vote left.</summary>
    Task<bool> VoteAsync(Guid id, Guid gameId, string subject, bool vote, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>The workspaces' public games that were made since then, latest first.</summary>
    Task<IReadOnlyList<EnterableGame>> EnterableAsync(IReadOnlyCollection<string> workspaces, DateTimeOffset since,
        CancellationToken ct = default);
}

/// <param name="Theme">Null until the jam starts; operators see it before.</param>
/// <param name="Phase">One of <see cref="JamPhases"/>.</param>
public sealed record JamView(Guid Id, string Title, string? Theme, string Description, DateTimeOffset StartsAt,
    DateTimeOffset EndsAt, DateTimeOffset VotingEndsAt, string Phase, int Entries)
{
    public static JamView Of(Jam jam, int entries, DateTimeOffset now, bool forOperator)
    {
        var phase = jam.PhaseAt(now);
        return new(jam.Id, jam.Title, phase == JamPhases.Upcoming && !forOperator ? null : jam.Theme, jam.Description,
            jam.StartsAt, jam.EndsAt, jam.VotingEndsAt, phase, entries);
    }
}

public sealed record JamListView(IReadOnlyList<JamView> Items, bool CanManage);

/// <param name="Mine">The person belongs to its workspace, so they can't vote for it.</param>
/// <param name="Votes">Null until the voting is over.</param>
public sealed record JamEntryView(GameCardView Game, bool Mine, bool Voted, int? Votes);

public sealed record EnterableGame(Guid Id, string Title, string WorkspaceId);

/// <param name="Entries">The most votes first once the voting is over, and until then in another order each day.</param>
/// <param name="Enterable">What the person can enter now, their entries included.</param>
public sealed record JamPageView(JamView Jam, bool CanManage, IReadOnlyList<JamEntryView> Entries,
    IReadOnlyList<EnterableGame> Enterable, int VotesLeft);

/// <summary><c>GET /api/jams</c>, the one that starts last first.</summary>
public sealed record ListJamsQuery(string? Subject) : IRequest<JamListView>
{
    public const int MaxListed = 100;
}

/// <summary>Who runs jams in the app: operators, unless Administration does.</summary>
public sealed class JamManagers(OperatorOptions operators, AdministrationOptions administration)
{
    public bool Include(string? subject) => !administration.JamsEnabled && operators.IsOperator(subject);
}

public sealed class ListJamsQueryHandler(IJamStore jams, JamManagers managers, TimeProvider clock)
    : IRequestHandler<ListJamsQuery, JamListView>
{
    public async Task<JamListView> Handle(ListJamsQuery request, CancellationToken cancellationToken)
    {
        var canManage = managers.Include(request.Subject);
        var now = clock.GetUtcNow();
        return new([.. (await jams.ListAsync(ListJamsQuery.MaxListed, cancellationToken))
            .Select(found => JamView.Of(found.Jam, found.Entries, now, canManage))], canManage);
    }
}

/// <summary><c>GET /api/jams/{id}</c>: the jam with the entries that the catalog would show now.</summary>
public sealed record GetJamQuery(string? Subject, Guid Id) : IRequest<JamPageView?>;

public sealed class GetJamQueryHandler(IJamStore jams, GameCatalogService catalog, IGameMediaRepository media,
    IGameLikes likes, IWorkspaceDirectory directory, JamManagers managers, TimeProvider clock)
    : IRequestHandler<GetJamQuery, JamPageView?>
{
    public async Task<JamPageView?> Handle(GetJamQuery request, CancellationToken cancellationToken)
    {
        if (await jams.FindAsync(request.Id, cancellationToken) is not { } jam) return null;
        var now = clock.GetUtcNow();
        var canManage = managers.Include(request.Subject);
        var mine = request.Subject is { } subject ? await directory.ListAsync(subject, cancellationToken) : [];
        var voted = request.Subject is { } voter ? await jams.VotesAsync(jam.Id, voter, cancellationToken) : [];
        var entries = await EntriesAsync(jam, request.Subject, mine, voted, now, cancellationToken);
        var editing = mine.Where(w => w.Role != nameof(WorkspaceRole.Viewer)).Select(w => w.Id).ToArray();
        IReadOnlyList<EnterableGame> enterable = jam.PhaseAt(now) == JamPhases.Open && editing.Length > 0
            ? await jams.EnterableAsync(editing, jam.StartsAt, cancellationToken) : [];
        return new(JamView.Of(jam, entries.Count, now, canManage), canManage, entries, enterable,
            Math.Max(0, Jam.MaxVotes - voted.Count));
    }

    private async Task<IReadOnlyList<JamEntryView>> EntriesAsync(Jam jam, string? viewer, IReadOnlyList<WorkspaceView> mine,
        IReadOnlyList<Guid> voted, DateTimeOffset now, CancellationToken ct)
    {
        var stored = (await jams.EntriesAsync(jam.Id, ct)).ToDictionary(entry => entry.GameId);
        if (stored.Count == 0) return [];
        var games = (await catalog.ListAsync(viewer, Jam.MaxEntries, search: new CatalogSearch([], IncludeMature: true, Jam: jam.Id),
            sort: CatalogSorts.New, ct: ct)).Select(found => found.Game).Where(game => stored.ContainsKey(game.Access.Id)).ToList();
        var cards = await GameCards.CatalogAsync(games, media, likes, ct);
        var over = jam.PhaseAt(now) == JamPhases.Over;
        var views = cards.Select(card => new JamEntryView(card,
            mine.Any(workspace => workspace.Id == stored[card.Id].WorkspaceId), voted.Contains(card.Id),
            over ? stored[card.Id].Votes : null));
        // Nobody's entry is always on top while people vote.
        var day = DateOnly.FromDateTime(now.UtcDateTime).DayNumber;
        return [.. over ? views.OrderByDescending(view => view.Votes)
            : views.OrderBy(view => Shuffled(view.Game.Id, day))];
    }

    private static ulong Shuffled(Guid id, int day)
    {
        Span<byte> bytes = stackalloc byte[20];
        id.TryWriteBytes(bytes);
        BitConverter.TryWriteBytes(bytes[16..], day);
        return BitConverter.ToUInt64(SHA256.HashData(bytes));
    }
}

/// <summary>
/// <c>POST /api/jams</c> (<see cref="Id"/> null) or <c>PUT /api/jams/{id}</c>, for operators; not found for anyone else.
/// The dates can change at any time, so a deadline can move.
/// </summary>
public sealed record SaveJamCommand(string? Subject, Guid? Id, string? Title, string? Theme, string? Description,
    DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, DateTimeOffset? VotingEndsAt) : IRequest<JamView?>
{
    public Jam ToJam(Guid id) => new(id, Title!.Trim(), Theme!.Trim(), Description?.Trim() ?? "",
        StartsAt!.Value.ToUniversalTime(), EndsAt!.Value.ToUniversalTime(), VotingEndsAt!.Value.ToUniversalTime());
}

public sealed class SaveJamCommandValidator : AbstractValidator<SaveJamCommand>
{
    public SaveJamCommandValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(80);
        RuleFor(x => x.Theme).NotEmpty().MaximumLength(160);
        RuleFor(x => x.Description).MaximumLength(2000);
        RuleFor(x => x.StartsAt).NotNull();
        RuleFor(x => x.EndsAt).NotNull();
        RuleFor(x => x.VotingEndsAt).NotNull();
        RuleFor(x => x).Must(x => x.StartsAt < x.EndsAt && x.EndsAt < x.VotingEndsAt)
            .When(x => x is { StartsAt: not null, EndsAt: not null, VotingEndsAt: not null })
            .WithMessage("A jam starts, then stops taking entries, then its voting ends.");
    }
}

public sealed class SaveJamCommandHandler(IJamStore jams, JamManagers managers, TimeProvider clock)
    : IRequestHandler<SaveJamCommand, JamView?>
{
    public async Task<JamView?> Handle(SaveJamCommand request, CancellationToken cancellationToken)
    {
        if (!managers.Include(request.Subject)) return null;
        if (request.Id is { } id && await jams.FindAsync(id, cancellationToken) is null) return null;
        var jam = request.ToJam(request.Id ?? Guid.CreateVersion7());
        await jams.SaveAsync(jam, cancellationToken);
        return JamView.Of(jam, (await jams.EntriesAsync(jam.Id, cancellationToken)).Count, clock.GetUtcNow(), forOperator: true);
    }
}

/// <summary><c>DELETE /api/jams/{id}</c>, for operators. The games stay; the entries and votes go.</summary>
public sealed record DeleteJamCommand(string? Subject, Guid Id) : IRequest<bool>;

public sealed class DeleteJamCommandHandler(IJamStore jams, JamManagers managers)
    : IRequestHandler<DeleteJamCommand, bool>
{
    public async Task<bool> Handle(DeleteJamCommand request, CancellationToken cancellationToken) =>
        managers.Include(request.Subject) && await jams.DeleteAsync(request.Id, cancellationToken);
}

public enum JamOutcome
{
    Done,
    NotFound,

    /// <summary>Not the time for it: the jam takes no entries, or no votes, now.</summary>
    WrongPhase,

    /// <summary>Not a public game made since the jam started.</summary>
    NotEnterable,
    Full,
    OwnEntry,
    NoVotesLeft
}

/// <summary>
/// <c>PUT /api/jams/{id}/entries/{gameId}</c>: an editor enters a public game that was made since the jam started, in place
/// of their workspace's earlier entry.
/// </summary>
public sealed record EnterJamCommand(string? Subject, Guid Id, Guid GameId) : IRequest<JamOutcome>;

public sealed class EnterJamCommandHandler(IJamStore jams, IStudioGameStore games, IWorkspaceMemberships memberships,
    TimeProvider clock) : IRequestHandler<EnterJamCommand, JamOutcome>
{
    public async Task<JamOutcome> Handle(EnterJamCommand request, CancellationToken cancellationToken)
    {
        if (await jams.FindAsync(request.Id, cancellationToken) is not { } jam ||
            await games.FindAsync(request.GameId, edit: false, cancellationToken) is not { } game ||
            !await StudioAccess.IsEditorAsync(memberships, game.WorkspaceId, request.Subject, cancellationToken))
            return JamOutcome.NotFound;
        var now = clock.GetUtcNow();
        if (jam.PhaseAt(now) != JamPhases.Open) return JamOutcome.WrongPhase;
        if (!(await jams.EnterableAsync([game.WorkspaceId], jam.StartsAt, cancellationToken)).Any(g => g.Id == game.Id))
            return JamOutcome.NotEnterable;
        return await jams.EnterAsync(jam.Id, game.Id, game.WorkspaceId, now, cancellationToken) == EntryChange.Full
            ? JamOutcome.Full : JamOutcome.Done;
    }
}

/// <summary>
/// <c>DELETE /api/jams/{id}/entries/{gameId}</c>: an editor of the game takes it out at any time, or an operator does. Its
/// votes go with it.
/// </summary>
public sealed record LeaveJamCommand(string? Subject, Guid Id, Guid GameId) : IRequest<JamOutcome>;

public sealed class LeaveJamCommandHandler(IJamStore jams, IWorkspaceMemberships memberships, JamManagers managers)
    : IRequestHandler<LeaveJamCommand, JamOutcome>
{
    public async Task<JamOutcome> Handle(LeaveJamCommand request, CancellationToken cancellationToken)
    {
        var entry = (await jams.EntriesAsync(request.Id, cancellationToken)).FirstOrDefault(e => e.GameId == request.GameId);
        if (entry is null || !managers.Include(request.Subject) &&
            !await StudioAccess.IsEditorAsync(memberships, entry.WorkspaceId, request.Subject, cancellationToken))
            return JamOutcome.NotFound;
        await jams.LeaveAsync(request.Id, request.GameId, cancellationToken);
        return JamOutcome.Done;
    }
}

/// <summary>
/// <c>PUT</c> (vote) or <c>DELETE</c> (take back) <c>/api/jams/{id}/votes/{gameId}</c>, while the jam's voting is on: up to
/// <see cref="Jam.MaxVotes"/> entries for each person, none of them from a workspace of their own.
/// </summary>
public sealed record VoteInJamCommand(string Subject, Guid Id, Guid GameId, bool Vote) : IRequest<JamOutcome>;

public sealed class VoteInJamCommandHandler(IJamStore jams, GameReadService access, IWorkspaceMemberships memberships,
    TimeProvider clock) : IRequestHandler<VoteInJamCommand, JamOutcome>
{
    public async Task<JamOutcome> Handle(VoteInJamCommand request, CancellationToken cancellationToken)
    {
        if (await jams.FindAsync(request.Id, cancellationToken) is not { } jam ||
            (await jams.EntriesAsync(jam.Id, cancellationToken)).FirstOrDefault(e => e.GameId == request.GameId) is not { } entry)
            return JamOutcome.NotFound;
        var now = clock.GetUtcNow();
        if (jam.PhaseAt(now) != JamPhases.Voting) return JamOutcome.WrongPhase;
        if (request.Vote)
        {
            var read = await access.ReadAsync(request.GameId, request.Subject, preview: false, cancellationToken);
            // Only what everybody finds on the jam's page: not an entry that its publisher shares with a few people now.
            if (read.Game is not { Access.Audience: GameAudience.Public }) return JamOutcome.NotFound;
            if (await memberships.GetAsync(entry.WorkspaceId, request.Subject, cancellationToken) is not null)
                return JamOutcome.OwnEntry;
        }
        return await jams.VoteAsync(jam.Id, request.GameId, request.Subject, request.Vote, now, cancellationToken)
            ? JamOutcome.Done : JamOutcome.NoVotesLeft;
    }
}
