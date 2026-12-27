using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Contracts.Formats;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;

namespace Ayrport.Application.GameServices;

/// <summary>
/// How a board ranks and shows its scores, set by the game's editors in the studio. Scores stay integers: a time is
/// milliseconds, a decimal is the integer over 10^<see cref="Decimals"/>.
/// </summary>
public sealed record BoardSettings(string? Title, string Order, string Format, int Decimals)
{
    /// <summary>A board the game made by submitting to it: higher wins, shown as integers, named by its key.</summary>
    public static readonly BoardSettings Default = new(null, BoardOrders.Descending, BoardFormats.Integer, 0);

    public bool Ascending => Order == BoardOrders.Ascending;
}

public static class BoardOrders
{
    /// <summary>Higher wins (points).</summary>
    public const string Descending = "descending";

    /// <summary>Lower wins (times, strokes, moves).</summary>
    public const string Ascending = "ascending";

    public static bool IsValid(string? order) => order is Descending or Ascending;
}

public static class BoardFormats
{
    public const string Integer = "integer";

    /// <summary>Milliseconds, shown as 1:23.456.</summary>
    public const string Time = "time";

    /// <summary>The integer over 10^decimals, shown as 12.34.</summary>
    public const string Decimal = "decimal";

    public const int MaxDecimals = 4;
    public const int MaxTitleLength = 40;

    public static bool IsValid(string? format) => format is Integer or Time or Decimal;

    /// <summary>A decimal board has 1 to <see cref="MaxDecimals"/> decimals; any other, none.</summary>
    public static bool ValidDecimals(string? format, int decimals) =>
        format == Decimal ? decimals is >= 1 and <= MaxDecimals : decimals == 0;
}

/// <summary>A board as stored: its key, settings and when it was made (by the studio or a preview's first score).</summary>
public sealed record GameBoardRow(string Board, BoardSettings Settings, DateTimeOffset CreatedAt);

/// <summary>One of a board's top scores on the game's page: its rank, the player (null: anonymous) and whether it is the caller's.</summary>
public sealed record GameBoardEntry(int Rank, ProfileSummary? Player, long Score, bool Mine);

/// <summary>
/// A board's totals on the published game, its top <see cref="GameBoards.TopSize"/>, and the player's own best on it
/// (null when they have none).
/// </summary>
public sealed record GameBoardFacts(GameBoardRow Board, int Players, long TopScore, long? MyScore, int? MyRank,
    IReadOnlyList<GameBoardEntry> Top);

public static class GameBoards
{
    /// <summary>Entries in each board's top on the game's page.</summary>
    public const int TopSize = 10;
}

/// <summary>A board in the studio: its settings and how many players have scores, published and in preview.</summary>
public sealed record StudioBoardFacts(GameBoardRow Board, int Players, int PreviewPlayers);

public enum BoardSave { Saved, BoardLimit, Unavailable, PublishedGameEditForbidden }

public interface IGameBoardStore
{
    /// <summary>
    /// The published game's boards with scores (never the publisher's preview scores), by key, each with its players,
    /// best score and top <see cref="GameBoards.TopSize"/> by its order; with <paramref name="subject"/>, their own best
    /// and rank (1 + the players with a better score).
    /// </summary>
    Task<IReadOnlyList<GameBoardFacts>> ListAsync(Guid gameId, string? subject, CancellationToken ct = default);

    /// <summary>Every board of the game, by key, with its players in each partition.</summary>
    Task<IReadOnlyList<StudioBoardFacts>> ListStudioAsync(Guid gameId, CancellationToken ct = default);

    /// <summary>
    /// Sets the board's settings, making it when it is new, which needs room under
    /// <see cref="GameScores.MaxBoards"/> (counted with the boards previews make, one creation at a time per game).
    /// </summary>
    Task<BoardSave> SaveAsync(Guid gameId, string board, BoardSettings settings, DateTimeOffset now,
        bool draftOnly = false, CancellationToken ct = default);

    /// <summary>Deletes the board with all its scores, in both partitions; false when there was none.</summary>
    Task<bool> DeleteAsync(Guid gameId, string board, DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>A scoreboard as the game's page shows it.</summary>
public sealed record GameBoardView(string Board, string Title, string Order, string Format, int Decimals, int Players,
    long TopScore, long? MyScore, int? MyRank, IReadOnlyList<GameBoardEntry> Top);

/// <summary>A board in the studio.</summary>
public sealed record StudioBoardView(string Board, string? Title, string Order, string Format, int Decimals,
    int Players, int PreviewPlayers, DateTimeOffset CreatedAt)
{
    public static StudioBoardView Of(StudioBoardFacts facts) => new(facts.Board.Board, facts.Board.Settings.Title,
        facts.Board.Settings.Order, facts.Board.Settings.Format, facts.Board.Settings.Decimals, facts.Players,
        facts.PreviewPlayers, facts.Board.CreatedAt);
}

public static class BoardTitles
{
    /// <summary>The board's title, or its key made readable ("best_time" reads "Best time").</summary>
    public static string For(string board, string? title)
    {
        if (!string.IsNullOrEmpty(title))
            return title;
        var words = string.Join(' ', board.Split(['_', '-'], StringSplitOptions.RemoveEmptyEntries));
        return words.Length == 0 ? board : char.ToUpperInvariant(words[0]) + words[1..];
    }
}

/// <summary>
/// <c>GET /api/games/{gameId}/scores</c>: the game's scoreboards for its page, with the access of
/// <c>GET /api/games/{gameId}</c> (null: not found): totals, each board's top ten with the players who show
/// their names (never the ids of others) and the caller's own standing. Scores are what games reported through the
/// SDK, not verified.
/// </summary>
public sealed record ListGameBoardsQuery(string? Subject, Guid GameId) : IRequest<IReadOnlyList<GameBoardView>?>;

public sealed class ListGameBoardsQueryHandler(GameReadService access, IGameBoardStore boards)
    : IRequestHandler<ListGameBoardsQuery, IReadOnlyList<GameBoardView>?>
{
    public async Task<IReadOnlyList<GameBoardView>?> Handle(ListGameBoardsQuery request,
        CancellationToken cancellationToken)
    {
        if ((await access.ReadAsync(request.GameId, request.Subject, preview: false, cancellationToken)).Game is not
            { Access.Audience: var audience })
            return null;
        return (await boards.ListAsync(request.GameId, request.Subject, cancellationToken))
            .Select(b => new GameBoardView(b.Board.Board, BoardTitles.For(b.Board.Board, b.Board.Settings.Title),
                b.Board.Settings.Order, b.Board.Settings.Format, b.Board.Settings.Decimals, b.Players, b.TopScore,
                b.MyScore, b.MyRank,
                [.. b.Top.Select(e => e with { Player = e.Player?.NextTo(audience) })]))
            .ToList();
    }
}

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/games/{gameId}/boards</c>: the game's boards with their settings, for its
/// editors (any role but Viewer).
/// </summary>
public sealed record ListStudioBoardsQuery(string? Subject, string WorkspaceId, Guid GameId)
    : IRequest<StudioResult<IReadOnlyList<StudioBoardView>>>;

public sealed class ListStudioBoardsQueryHandler(IStudioGameStore games, IWorkspaceMemberships memberships,
    IGameBoardStore boards) : IRequestHandler<ListStudioBoardsQuery, StudioResult<IReadOnlyList<StudioBoardView>>>
{
    public async Task<StudioResult<IReadOnlyList<StudioBoardView>>> Handle(ListStudioBoardsQuery request,
        CancellationToken cancellationToken)
    {
        if (!await BoardEditors.MayEditAsync(games, memberships, request.Subject, request.WorkspaceId, request.GameId,
                cancellationToken))
            return StudioOutcome.NotFound;
        return StudioResult<IReadOnlyList<StudioBoardView>>.Ok(
            (await boards.ListStudioAsync(request.GameId, cancellationToken)).Select(StudioBoardView.Of).ToList());
    }
}

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/games/{gameId}/boards/{board}</c>: an editor sets a board's title, order and
/// format. Creates the board if needed. Changes are live immediately. Changing the order preserves each player's
/// best score under the previous order. Delete the board to start it over.
/// </summary>
public sealed record SaveBoardCommand(string? Subject, string WorkspaceId, Guid GameId, string Board, string? Title,
    string? Order, string? Format, int Decimals, bool DraftOnly = false) : IRequest<StudioResult<StudioBoardView>>;

public sealed class SaveBoardCommandValidator : AbstractValidator<SaveBoardCommand>
{
    private const string Invalid =
        "Use letters, digits, - and _ for the key, a title of one line, and a listed order and format.";
    private const int MaxKey = 32;

    public SaveBoardCommandValidator()
    {
        ClassLevelCascadeMode = CascadeMode.Stop;
        RuleFor(x => x.Board).Must(b => b.Length is >= 1 and <= MaxKey && GameScores.IsBoardKey(b))
            .WithMessage($"Use up to {MaxKey} letters, digits, - and _ for the board's key.");
        RuleFor(x => x.Title).Must(t => string.IsNullOrWhiteSpace(t) ||
                ShownText.Clean(t, BoardFormats.MaxTitleLength) is not null)
            .WithMessage(Invalid);
        RuleFor(x => x.Order).Must(BoardOrders.IsValid).WithMessage(Invalid);
        RuleFor(x => x.Format).Must(BoardFormats.IsValid).WithMessage(Invalid);
        RuleFor(x => x.Decimals).Must((command, decimals) => BoardFormats.ValidDecimals(command.Format, decimals))
            .WithMessage(Invalid);
    }
}

public sealed class SaveBoardCommandHandler(IStudioGameStore games, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IGameBoardStore boards, TimeProvider clock) : IRequestHandler<SaveBoardCommand, StudioResult<StudioBoardView>>
{
    public async Task<StudioResult<StudioBoardView>> Handle(SaveBoardCommand request,
        CancellationToken cancellationToken)
    {
        var game = await games.FindAsync(request.GameId, edit: false, cancellationToken);
        if (game is null || game.WorkspaceId != request.WorkspaceId)
            return StudioOutcome.NotFound;
        var decision = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, request.WorkspaceId,
            request.Subject, cancellationToken);
        if (decision != AccessDecision.Allowed)
            return StudioAccess.Refusal(decision);
        if (game.IsHidden)
            return StudioOutcome.Hidden;
        var title = string.IsNullOrWhiteSpace(request.Title)
            ? null
            : ShownText.Clean(request.Title, BoardFormats.MaxTitleLength);
        var settings = new BoardSettings(title, request.Order!, request.Format!, request.Decimals);
        var saved = await boards.SaveAsync(request.GameId, request.Board, settings, clock.GetUtcNow(),
            request.DraftOnly, cancellationToken);
        if (saved == BoardSave.PublishedGameEditForbidden) return StudioOutcome.PublishedGameEditForbidden;
        if (saved == BoardSave.Unavailable) return StudioOutcome.NotFound;
        if (saved == BoardSave.BoardLimit) return StudioOutcome.BoardLimit;
        var view = (await boards.ListStudioAsync(request.GameId, cancellationToken))
            .SingleOrDefault(b => b.Board.Board == request.Board);
        // Another editor may have deleted this board after the save committed.
        if (view is null) return StudioOutcome.NotFound;
        return StudioResult<StudioBoardView>.Ok(StudioBoardView.Of(view));
    }
}

/// <summary>
/// <c>DELETE /api/workspaces/{workspaceId}/games/{gameId}/boards/{board}</c>: an editor deletes a board and every
/// score on it (published and preview). A game that submits to it again makes it again, with the default settings.
/// </summary>
public sealed record DeleteBoardCommand(string? Subject, string WorkspaceId, Guid GameId, string Board)
    : IRequest<StudioOutcome>;

public sealed class DeleteBoardCommandHandler(IStudioGameStore games, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IGameBoardStore boards, TimeProvider clock) : IRequestHandler<DeleteBoardCommand, StudioOutcome>
{
    public async Task<StudioOutcome> Handle(DeleteBoardCommand request, CancellationToken cancellationToken)
    {
        var game = await games.FindAsync(request.GameId, edit: false, cancellationToken);
        if (game is null || game.WorkspaceId != request.WorkspaceId)
            return StudioOutcome.NotFound;
        var decision = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, request.WorkspaceId,
            request.Subject, cancellationToken);
        if (decision != AccessDecision.Allowed)
            return StudioAccess.Refusal(decision);
        if (game.IsHidden)
            return StudioOutcome.Hidden;
        return await boards.DeleteAsync(request.GameId, request.Board, clock.GetUtcNow(), cancellationToken)
            ? StudioOutcome.Ok
            : StudioOutcome.NotFound;
    }
}

internal static class BoardEditors
{
    /// <summary>The game belongs to the workspace and the caller edits it (any role but Viewer).</summary>
    public static async Task<bool> MayEditAsync(IStudioGameStore games, IWorkspaceMemberships memberships,
        string? subject, string workspaceId, Guid gameId, CancellationToken ct)
    {
        var game = await games.FindAsync(gameId, edit: false, ct);
        return game is not null && game.WorkspaceId == workspaceId &&
            await StudioAccess.IsEditorAsync(memberships, game.WorkspaceId, subject, ct);
    }
}
