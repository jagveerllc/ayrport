using System.Text.Json;
using System.Text.RegularExpressions;
using Ayrport.Application.Common;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.WorkServices;

/// <summary>
/// The requests of a work by name, as the format has them: each reads its <c>with</c> into its own command or query. What has a wrong
/// form is refused here, before anything is read or changed, and members that a request doesn't know are ignored (MSG-9).
/// </summary>
public static partial class WorkServiceRequests
{
    /// <summary>The largest request as JSON (MSG-11): a whole save with what is around it.</summary>
    public const int MaxBytes = 1_200_000;

    /// <summary>The addition of an installation that has rooms. A work that wants them names it, as it does a service.</summary>
    public const string Rooms = "ayrport.org:rooms";

    public static IBaseRequest Read(WorkServiceCaller caller, WorkContents contents, string? service, JsonElement with)
    {
        if (with.ValueKind == JsonValueKind.Undefined) with = Nothing;
        if (with.ValueKind != JsonValueKind.Object) throw Invalid("A request has an object as \"with\".");
        if (!WorkJson.IsWhole(with)) throw Invalid("A text has half of a character.");
        if (service?.StartsWith("rooms.", StringComparison.Ordinal) == true && !contents.Asks(Rooms))
            throw new WorkServiceException(ServiceErrors.Unsupported, $"A work that has rooms says {Rooms} in \"uses\" or \"requires\".");
        return service switch
        {
            "saves.list" => new ListSavesQuery(caller),
            "saves.load" => new LoadSaveQuery(caller, Slot(with)),
            "saves.save" => new SaveCommand(caller, Slot(with), Data(with), Revision(with), contents.Version),
            "saves.delete" => new DeleteSaveCommand(caller, Slot(with), Revision(with)),
            "settings.load" => new LoadSettingsQuery(caller),
            "settings.update" => new UpdateSettingsCommand(caller, WorkSettings.ReadChanges(Member(with, "changes"))),
            "scores.submit" => new SubmitScoreCommand(caller, Board(contents, with), Score(with)),
            "scores.mine" => new GetMyScoreQuery(caller, Board(contents, with)),
            "scores.top" => new GetTopScoresQuery(caller, Board(contents, with)),
            "achievements.unlock" => new UnlockAchievementCommand(caller, Achievement(contents, with)),
            "achievements.list" => new ListAchievementsQuery(caller, [.. contents.Achievements.Select(one => one.Id)]),
            "person.get" => new GetPersonQuery(caller),
            "rooms.create" => new CreateRoomCommand(caller),
            "rooms.join" => new JoinRoomCommand(caller, RoomId(with)),
            "rooms.read" => new ReadRoomCommand(caller, RoomId(with), After(with)),
            "rooms.send" => new SendRoomMessageCommand(caller, RoomId(with), Text(with, "requestId"), MessageData(with)),
            "rooms.leave" => new LeaveRoomCommand(caller, RoomId(with)),
            "rooms.ticket" => new CreateSocketTicketCommand(caller, RoomId(with)),
            _ => throw new WorkServiceException(ServiceErrors.Unsupported, "There is no such request.")
        };
    }

    public static WorkServiceException Invalid(string message) => new(ServiceErrors.Invalid, message);

    /// <summary>The text <paramref name="key"/>, 1 to <paramref name="max"/> characters on one line.</summary>
    public static string Text(JsonElement with, string key, int max = 64) =>
        Member(with, key) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text &&
        WorkJson.Characters(text) <= max && !text.Any(char.IsControl) ? text : throw Invalid($"\"{key}\" is missing or has a wrong form.");

    /// <summary>What a message or a live event says to a room: a JSON object of at most <see cref="WorkRooms.MaxMessageBytes"/>.</summary>
    public static JsonElement MessageData(JsonElement with)
    {
        var data = Member(with, "data");
        if (data.ValueKind != JsonValueKind.Object) throw Invalid("The data of a message is an object.");
        return WorkJson.Bytes(data) <= WorkRooms.MaxMessageBytes ? data.Clone()
            : throw new WorkServiceException(ServiceErrors.TooLarge, $"The data of a message has at most {WorkRooms.MaxMessageBytes} bytes.");
    }

    private static readonly JsonElement Nothing = JsonElement.Parse("{}");

    private static JsonElement Member(JsonElement with, string key) => with.TryGetProperty(key, out var value) ? value : default;

    private static string Slot(JsonElement with) => Text(with, "slot") is var slot && Name().IsMatch(slot) ? slot
        : throw Invalid("A slot has 1 to 64 letters, digits, _ or -, and begins with a letter or a digit.");

    private static JsonElement Data(JsonElement with)
    {
        var data = Member(with, "data");
        if (data.ValueKind == JsonValueKind.Undefined) throw Invalid("\"data\" is missing.");
        return WorkJson.Bytes(data) <= WorkSaves.MaxBytes ? data
            : throw new WorkServiceException(ServiceErrors.TooLarge, "A save has at most 1 MiB of JSON.");
    }

    /// <summary>Null for an empty slot (MSG-13).</summary>
    private static long? Revision(JsonElement with)
    {
        var value = Member(with, "revision");
        if (value.ValueKind == JsonValueKind.Null) return null;
        return Whole(value) is >= 1 and { } revision ? revision
            : throw Invalid("\"revision\" is a whole number from 1 on, or null for an empty slot.");
    }

    private static long Score(JsonElement with) =>
        Whole(Member(with, "score")) is { } score && Math.Abs(score) <= WorkScores.MaxAbsolute ? score
            : throw Invalid("A score is a whole number from -1000000000000 to 1000000000000.");

    private static long? After(JsonElement with)
    {
        var value = Member(with, "after");
        if (value.ValueKind == JsonValueKind.Undefined) return null;
        return Whole(value) is >= 0 and { } after ? after : throw Invalid("\"after\" is the cursor of an earlier answer.");
    }

    /// <summary>A whole number that JavaScript has exactly, however it was written: 1e3 is one too.</summary>
    private static long? Whole(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && Math.Abs(number) <= 9007199254740991 &&
        Math.Truncate(number) == number ? (long)number : null;

    private static WorkBoard Board(WorkContents contents, JsonElement with)
    {
        var id = Text(with, "board");
        return contents.Boards.FirstOrDefault(board => board.Id == id) ??
            throw new WorkServiceException(ServiceErrors.NotFound, "The contents list has no such board.");
    }

    private static string Achievement(WorkContents contents, JsonElement with)
    {
        var id = Text(with, "id");
        return contents.Achievements.Any(one => one.Id == id) ? id
            : throw new WorkServiceException(ServiceErrors.NotFound, "The contents list has no such achievement.");
    }

    private static Guid RoomId(JsonElement with) => Guid.TryParse(Text(with, "roomId"), out var id) ? id
        : throw Invalid("\"roomId\" has a wrong form.");

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
