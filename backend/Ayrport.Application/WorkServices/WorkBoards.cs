using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;

namespace Ayrport.Application.WorkServices;

/// <summary>One of a board's top scores on the title's page: its rank, the player (null: no name) and whether it is the caller's.</summary>
public sealed record WorkBoardEntry(int Rank, ProfileSummary? Player, long Score, bool Mine);

/// <summary>What players reached on a board: how many they are, the best, the top and, for someone signed in, their own.</summary>
public sealed record WorkBoardFacts(int Players, long TopScore, long? MyScore, int? MyRank, IReadOnlyList<WorkBoardEntry> Top);

/// <summary>How many have a score on a board, players and makers who tested.</summary>
public sealed record WorkBoardPlayers(int Players, int TestPlayers);

public static class WorkBoards
{
    /// <summary>Entries in each board's top on the title's page.</summary>
    public const int TopSize = 10;
}

/// <summary>The scores of a title by board, for the people who look at it. Which boards there are says the version's file.</summary>
public interface IWorkBoardStore
{
    /// <summary>What players reached on each of these boards that has a score, never in tests.</summary>
    Task<IReadOnlyDictionary<string, WorkBoardFacts>> ListAsync(Guid workId, IReadOnlyList<WorkBoard> boards, string? subject,
        CancellationToken ct = default);

    Task<IReadOnlyDictionary<string, WorkBoardPlayers>> CountAsync(Guid workId, CancellationToken ct = default);

    /// <summary>Removes every score on the board, of players and of tests.</summary>
    Task ClearAsync(Guid workId, string board, CancellationToken ct = default);
}

/// <summary>A board on the title's page, as its file describes it.</summary>
/// <param name="Decimals">For a <c>number</c>: how many of its digits are after the point.</param>
public sealed record WorkBoardView(string Board, string Title, string Order, string Format, int Decimals, int Players,
    long TopScore, long? MyScore, int? MyRank, IReadOnlyList<WorkBoardEntry> Top);

/// <summary>A board of the active version in Studio.</summary>
public sealed record StudioBoardView(string Board, string Title, string Order, string Format, int Decimals, int Players, int TestPlayers);

/// <summary>
/// <c>GET /api/works/{workId}/scores</c>: the boards with scores in the order of the file, for whoever may see the title's page
/// (null: nobody). Others are named only when they agreed to it in this title.
/// </summary>
public sealed record ListWorkBoardsQuery(string? Subject, Guid WorkId) : IRequest<IReadOnlyList<WorkBoardView>?>;

public sealed class ListWorkBoardsQueryHandler(WorkReadService access, IWorkRepository works, IWorkBoardStore boards)
    : IRequestHandler<ListWorkBoardsQuery, IReadOnlyList<WorkBoardView>?>
{
    public async Task<IReadOnlyList<WorkBoardView>?> Handle(ListWorkBoardsQuery request, CancellationToken cancellationToken)
    {
        if ((await access.ReadAsync(request.WorkId, request.Subject, preview: false, cancellationToken)).Work is not
            { Access.Audience: var audience })
            return null;
        if (await works.GetActiveAsync(request.WorkId, cancellationToken) is not { Contents.Boards: { Count: > 0 } defined }) return [];
        var facts = await boards.ListAsync(request.WorkId, defined, request.Subject, cancellationToken);
        return [.. defined.Where(board => facts.ContainsKey(board.Id)).Select(board => (board, facts[board.Id])).Select(one =>
            new WorkBoardView(one.board.Id, one.board.Title, one.board.Order, one.board.Format, one.board.Decimals, one.Item2.Players,
                one.Item2.TopScore, one.Item2.MyScore, one.Item2.MyRank,
                [.. one.Item2.Top.Select(entry => entry with { Player = entry.Player?.NextTo(audience) })]))];
    }
}

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/works/{workId}/boards</c>: the boards of a version, for editors. Without one, of the active or
/// else the newest.
/// </summary>
public sealed record ListStudioBoardsQuery(string? Subject, string WorkspaceId, Guid WorkId, Guid? ReleaseId = null)
    : IRequest<StudioResult<IReadOnlyList<StudioBoardView>>>;

/// <summary>
/// <c>DELETE /api/workspaces/{workspaceId}/works/{workId}/boards/{board}/scores</c>: a board begins again. Also one that only an
/// earlier version had.
/// </summary>
public sealed record ClearBoardCommand(string? Subject, string WorkspaceId, Guid WorkId, string Board) : IRequest<StudioOutcome>;

public sealed class StudioBoardsHandler(IStudioWorkStore works, IWorkReleaseStore releases, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IWorkBoardStore boards, TimeProvider clock)
    : IRequestHandler<ListStudioBoardsQuery, StudioResult<IReadOnlyList<StudioBoardView>>>, IRequestHandler<ClearBoardCommand, StudioOutcome>
{
    public async Task<StudioResult<IReadOnlyList<StudioBoardView>>> Handle(ListStudioBoardsQuery request, CancellationToken ct)
    {
        if (await StudioViewers.FindAsync(works, memberships, request.Subject, request.WorkspaceId, request.WorkId, edit: false, ct)
            is not { } work) return StudioOutcome.NotFound;
        var version = await StudioViewers.VersionAsync(releases, work, request.ReleaseId, ct);
        if (version is null && request.ReleaseId is not null) return StudioOutcome.ReleaseNotFound;
        var defined = version?.Contents?.Boards ?? [];
        var players = await boards.CountAsync(request.WorkId, ct);
        return StudioResult<IReadOnlyList<StudioBoardView>>.Ok([.. defined.Select(board => new StudioBoardView(board.Id, board.Title,
            board.Order, board.Format, board.Decimals, players.GetValueOrDefault(board.Id)?.Players ?? 0,
            players.GetValueOrDefault(board.Id)?.TestPlayers ?? 0))]);
    }

    public async Task<StudioOutcome> Handle(ClearBoardCommand request, CancellationToken ct)
    {
        if (await works.FindAsync(request.WorkId, edit: false, ct) is not { } work || work.WorkspaceId != request.WorkspaceId)
            return StudioOutcome.NotFound;
        var decision = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, request.WorkspaceId, request.Subject, ct);
        if (decision != AccessDecision.Allowed) return StudioAccess.Refusal(decision);
        if (work.IsHidden) return StudioOutcome.Hidden;
        await boards.ClearAsync(request.WorkId, request.Board, ct);
        return StudioOutcome.Ok;
    }
}
