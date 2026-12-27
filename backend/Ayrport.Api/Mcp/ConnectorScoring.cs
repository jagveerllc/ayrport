using System.ComponentModel;
using Ayrport.Api.Auth;
using Ayrport.Application.GameServices;
using Ayrport.Application.Publishing;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ayrport.Api.Mcp;

public sealed record BoardInput(
    [property: Description("The key that the game sends scores to: up to 32 letters, digits, - and _")] string Key,
    [property: Description("What players read, up to 40 characters. The key made readable, unless given.")] string? Title = null,
    [property: Description("descending when more is better, such as points, ascending when less is, such as times")] string Order = BoardOrders.Descending,
    [property: Description("integer, time for milliseconds, or decimal for a whole number that is shown with decimals")] string Format = BoardFormats.Integer,
    [property: Description("For the format decimal: 1 to 4")] int Decimals = 0);

public sealed record AchievementChange(
    [property: Description("The id that the game unlocks: up to 32 letters, digits, - and _")] string Id,
    [property: Description("Up to 60 characters")] string Name,
    [property: Description("How to earn it, up to 200 characters")] string? Description = null,
    [property: Description("Players see it only once they have it")] bool Hidden = false);

/// <summary>The scoreboards and achievements of a game, which its code only names.</summary>
public sealed partial class ConnectorTools
{
    [McpServerTool(Name = "ayrport_edit_scoring", Title = "Set up scoreboards and achievements", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [McpMeta("securitySchemes", JsonValue = Write)]
    [Description("Add or change a game's scoreboards and achievements, which its code names by key and id. Each one that you send replaces the one with the same key or id, and the others stay. On a published game the change is visible at once and also needs publishing permission. Remove an achievement only when the person asked for it.")]
    public Task<CallToolResult> EditScoring(Guid titleId, [Description(TokenHint)] string stateToken, BoardInput[]? boards = null,
        AchievementChange[]? achievements = null, [Description("Ids of achievements to remove")] string[]? removeAchievements = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        if (boards is not { Length: > 0 } && achievements is not { Length: > 0 } && removeAchievements is not { Length: > 0 })
            throw new McpException("Send at least one board or achievement.");
        var game = await ForChangeAsync(grant, titleId, stateToken, ct);
        if (game.Kind != PublicationKinds.Game) throw new McpException("Only games have scoreboards and achievements.");
        if (game.IsPublished) RequireLiveEdit(grant);
        if ((boards ?? []).DistinctBy(board => board.Key).Count() != (boards ?? []).Length ||
            (achievements ?? []).Select(one => one.Id).Concat(removeAchievements ?? []).Distinct().Count() !=
            (achievements ?? []).Length + (removeAchievements ?? []).Length)
            throw new McpException("Send each board and each achievement once.");

        var all = (boards ?? []).Select(board => new SaveBoardCommand(grant.Subject, grant.WorkspaceId, titleId, board.Key, board.Title,
            board.Order, board.Format, board.Decimals, !grant.CanPublish)).ToArray();
        // Before the achievements change, which would stay when a board is refused.
        var rules = new SaveBoardCommandValidator();
        foreach (var board in all)
            if (rules.Validate(board) is { IsValid: false } wrong) throw new McpException($"Board {board.Board}: {wrong.Errors[0].ErrorMessage}");
        if (achievements is { Length: > 0 } || removeAchievements is { Length: > 0 })
        {
            var list = Value(await sender.Send(new GetStudioAchievementsQuery(grant.Subject, grant.WorkspaceId, titleId), ct)).Achievements
                .Select(one => new AchievementInput(one.Id, one.Name, one.Description, one.Hidden)).ToList();
            if ((removeAchievements ?? []).Where(id => list.All(one => one.Id != id)).ToArray() is [var unknown, ..])
                throw new McpException($"The game has no achievement {unknown}. ayrport_title lists them.");
            list.RemoveAll(one => removeAchievements?.Contains(one.Id) == true);
            foreach (var one in achievements ?? [])
            {
                var next = new AchievementInput(one.Id, one.Name, one.Description, one.Hidden);
                if (list.FindIndex(old => old.Id == one.Id) is >= 0 and var at) list[at] = next;
                else list.Add(next);
            }
            Value(await sender.Send(new SaveAchievementsCommand(grant.Subject, grant.WorkspaceId, titleId, list, !grant.CanPublish, stateToken), ct));
        }
        foreach (var board in all) Value(await sender.Send(board, ct));
        return Result(new { title = Title(grant, await FindAsync(grant, titleId, ct)), scoring = await ScoringAsync(grant, titleId, ct) });
    });

    private async Task<object> ScoringAsync(AgentGrant grant, Guid titleId, CancellationToken ct) => new
    {
        boards = Value(await sender.Send(new ListStudioBoardsQuery(grant.Subject, grant.WorkspaceId, titleId), ct))
            .Select(board => new { key = board.Board, board.Title, board.Order, board.Format, board.Decimals, board.Players }),
        achievements = Value(await sender.Send(new GetStudioAchievementsQuery(grant.Subject, grant.WorkspaceId, titleId), ct)).Achievements
            .Select(one => new { one.Id, one.Name, one.Description, one.Hidden, one.Players })
    };
}
