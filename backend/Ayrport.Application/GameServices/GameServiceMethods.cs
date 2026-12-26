using System.Text;
using System.Text.Json;
using Ayrport.Application.Players;
using MediatR;

namespace Ayrport.Application.GameServices;

/// <summary>
/// The game-service methods by name: each reads its payload (exactly its own fields, each checked) into its own
/// request. A payload the method doesn't accept is refused here, before any data is read; the access check has
/// already passed (<see cref="CallGameServiceCommandHandler"/>).
/// </summary>
public static class GameServiceMethods
{
    public static IBaseRequest Read(GameServiceCaller caller, string method, JsonElement payload)
    {
        switch (method)
        {
            case "getPlayer":
                Keys(payload);
                return new GetPlayerQuery(caller);
            case "loadPreferences":
                Keys(payload);
                return new LoadPreferencesQuery(caller);
            case "updatePreferences":
                Keys(payload, "patch");
                if (!payload.TryGetProperty("patch", out var patch))
                    throw GamePreferences.Invalid();
                return new UpdatePreferencesCommand(caller, GamePreferences.ValidatePatch(patch));
            case "submitScore":
            {
                Keys(payload, "board", "score");
                var board = Board(payload);
                if (!payload.TryGetProperty("score", out var value) || value.ValueKind != JsonValueKind.Number ||
                    !value.TryGetInt64(out var score) || Math.Abs((decimal)score) > GameScores.MaxAbsoluteScore)
                    throw new GameServiceException(400, "invalid-score",
                        "Score must be an integer between -1e12 and 1e12.");
                return new SubmitScoreCommand(caller, board, score);
            }
            case "leaderboard":
                Keys(payload, "board");
                return new GetLeaderboardQuery(caller, Board(payload));
            case "myScore":
                Keys(payload, "board");
                return new GetMyScoreQuery(caller, Board(payload));
            case "unlockAchievement":
            {
                Keys(payload, "achievement");
                var achievement = Text(payload, "achievement", 32);
                if (!GameAchievements.IsId(achievement))
                    throw new GameServiceException(400, "invalid-achievement", "Invalid achievement id.");
                return new UnlockAchievementCommand(caller, achievement);
            }
            case "listAchievements":
                Keys(payload);
                return new ListAchievementsQuery(caller);
            case "createRoom":
                Keys(payload);
                return new CreateRoomCommand(caller);
            case "joinRoom":
                Keys(payload, "roomId");
                return new JoinRoomCommand(caller, RoomId(payload));
            case "readRoom":
            {
                Keys(payload, "roomId", "after");
                var room = RoomId(payload);
                long? after = null;
                if (payload.TryGetProperty("after", out var cursor))
                {
                    if (cursor.ValueKind != JsonValueKind.Number || !cursor.TryGetInt64(out var value) || value < 0)
                        throw InvalidCursor();
                    after = value;
                }
                return new ReadRoomCommand(caller, room, after);
            }
            case "sendMessage":
            {
                Keys(payload, "roomId", "requestId", "data");
                var room = RoomId(payload);
                return new SendRoomMessageCommand(caller, room, Text(payload, "requestId"), MessageData(payload));
            }
            case "leaveRoom":
                Keys(payload, "roomId");
                return new LeaveRoomCommand(caller, RoomId(payload));
            case "socketTicket":
                Keys(payload, "roomId");
                return new CreateSocketTicketCommand(caller, RoomId(payload));
            default:
                throw new GameServiceException(400, "unsupported-method", "Unsupported service method.");
        }
    }

    /// <summary>The payload is an object with no field but <paramref name="allowed"/> (each optional here).</summary>
    public static void Keys(JsonElement payload, params string[] allowed)
    {
        if (payload.ValueKind != JsonValueKind.Object || payload.EnumerateObject().Any(p => !allowed.Contains(p.Name)))
            throw new GameServiceException(400, "invalid-request", "Unexpected request fields.");
    }

    /// <summary>
    /// The string field <paramref name="key"/>, 1 to <paramref name="max"/> UTF-16 code units long, on one line.
    /// </summary>
    public static string Text(JsonElement payload, string key, int max = 64)
    {
        if (!payload.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String ||
            value.GetString() is not { } text || text.Length < 1 || text.Length > max || text.Any(char.IsControl))
            throw new GameServiceException(400, "invalid-request", $"Invalid {key}.");
        return text;
    }

    /// <summary>A board's key: 1 to 32 letters, digits, underscores or hyphens.</summary>
    public static string Board(JsonElement payload)
    {
        var board = Text(payload, "board", 32);
        if (!GameScores.IsBoardKey(board))
            throw new GameServiceException(400, "invalid-board", "Invalid board name.");
        return board;
    }

    public static Guid RoomId(JsonElement payload) => Guid.TryParse(Text(payload, "roomId"), out var id)
        ? id
        : throw new GameServiceException(400, "invalid-request", "Invalid roomId.");

    /// <summary>A room message's or live event's data: a JSON object of at most 2 KiB UTF-8.</summary>
    public static JsonElement MessageData(JsonElement payload)
    {
        if (!payload.TryGetProperty("data", out var body) || body.ValueKind != JsonValueKind.Object ||
            Encoding.UTF8.GetByteCount(body.GetRawText()) > GameRooms.MaxMessageBytes)
            throw new GameServiceException(400, "invalid-message",
                "Message data must be a JSON object no larger than 2 KiB.");
        return body.Clone();
    }

    public static GameServiceException InvalidCursor() => new(400, "invalid-cursor", "Invalid message cursor.");
}

/// <summary><c>getPlayer</c>: the player's pseudonym in this game, never their account.</summary>
public sealed record GetPlayerQuery(GameServiceCaller Caller) : IRequest<PlayerView>;

/// <summary><c>getPlayer</c>: the player's id in this game, and their handle when they show it.</summary>
public sealed record PlayerView(string PlayerId, string? Name);

public sealed class GetPlayerQueryHandler(IPlayerNameStore names) : IRequestHandler<GetPlayerQuery, PlayerView>
{
    public async Task<PlayerView> Handle(GetPlayerQuery request, CancellationToken cancellationToken) =>
        new(request.Caller.PlayerId, await names.FindAsync(request.Caller.Subject, cancellationToken));
}
