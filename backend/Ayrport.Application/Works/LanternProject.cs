using System.Text.Json;
using static Ayrport.Application.Works.ProjectJson;

namespace Ayrport.Application.Works;

/// <summary>Check the persisted schema and bounded editor data. A draft may still have unresolved puzzles or links.</summary>
internal static class LanternProject
{
    public const string Compiler = "lantern-v1";

    private const string Art = "6332cdbe643a6f60bf697011427dda4a044683cae9ef984c79053a669737937d";

    // Match Lantern's isProject. Incomplete values must survive autosave, even when they block a build.
    public static bool Valid(JsonElement value) =>
        Fields(value, "format", "kit", "simulation", "seed", "jump", "progression", "assets", "bindings", "challenge", "levels") &&
        Text(value, "format") == "game/project.v1" && Text(value, "kit") == Compiler &&
        Text(value, "progression") == "checkpoint.v1" && Integer(value, "simulation", 1, 1) &&
        Integer(value, "seed") && Integer(value, "jump") &&
        value.TryGetProperty("assets", out var assets) && Fields(assets, "art") && Text(assets, "art") == Art &&
        value.TryGetProperty("bindings", out var bindings) && Fields(bindings, "left", "right", "jump", "restart") &&
        Text(bindings, "left") == "ArrowLeft" && Text(bindings, "right") == "ArrowRight" &&
        Text(bindings, "jump") == "Space" && Text(bindings, "restart") == "KeyR" &&
        Challenge(value) && Array(value, "levels", 1, 8, Level);

    private static bool Level(JsonElement level) =>
        Fields(level, "id", "name", "hint", "tiles", "entities", "rules") &&
        Line(level, "name", 40) && Line(level, "hint", 140) &&
        Array(level, "tiles", 10, 10, row => row.ValueKind == JsonValueKind.String && row.GetString() is { Length: 20 } tiles &&
            tiles.All(c => c is '#' or '.'), ids: false) &&
        Array(level, "entities", 0, 40, entity => Point(entity) && Text(entity, "kind") switch
        {
            "spawn" or "exit" or "plate" or "door" or "checkpoint" or "lantern" => Fields(entity, "id", "kind", "x", "y"),
            "platform" => Fields(entity, "id", "kind", "x", "y", "to") && entity.TryGetProperty("to", out var to) &&
                Fields(to, "x", "y") && Point(to),
            _ => false
        }) &&
        Array(level, "rules", 0, 16, rule => Integer(rule, "seconds") && Integer(rule, "count") &&
            Reference(rule, "door") && Text(rule, "trigger") switch
            {
                "plate" => Fields(rule, "id", "trigger", "source", "count", "door", "seconds") && Reference(rule, "source"),
                "collect" => Fields(rule, "id", "trigger", "count", "door", "seconds"),
                _ => false
            });

    public static bool Buildable(JsonElement value)
    {
        if (!Valid(value) || !Integer(value, "jump", 8, 16) || !Integer(value, "seed", 0, uint.MaxValue)) return false;
        if (!PlayableChallenge(value)) return false;
        var levels = value.GetProperty("levels").EnumerateArray();
        foreach (var level in levels)
        {
            var entities = level.GetProperty("entities").EnumerateArray();
            bool Matches(string kind, string? id) => entities.Any(e => Text(e, "kind") == kind && Text(e, "id") == id);
            if (string.IsNullOrWhiteSpace(Text(level, "name")) || entities.Count(e => Text(e, "kind") == "spawn") != 1 ||
                entities.Count(e => Text(e, "kind") == "exit") != 1) return false;
            var rules = level.GetProperty("rules").EnumerateArray();
            var tiles = level.GetProperty("tiles");
            var occupied = new HashSet<(int X, int Y)>();
            bool Open((int X, int Y) position) => tiles[position.Y].GetString()![position.X] == '.';
            foreach (var entity in entities)
            {
                var cell = Cell(entity);
                if (!Open(cell) || !occupied.Add(cell)) return false;
                if (entity.TryGetProperty("to", out var to))
                {
                    var end = Cell(to);
                    if (end == cell || !Open(end)) return false;
                }
                if (Text(entity, "kind") == "door" && !rules.Any(rule => Text(rule, "door") == Text(entity, "id")))
                    return false;
            }

            var lanterns = entities.Count(e => Text(e, "kind") == "lantern");
            foreach (var rule in rules)
            {
                var plate = Text(rule, "trigger") == "plate";
                if (!Integer(rule, "seconds", 0, 60) || !Integer(rule, "count", 1, plate ? 1 : Math.Min(lanterns, 9)) ||
                    !Matches("door", Text(rule, "door")) || plate && !Matches("plate", Text(rule, "source"))) return false;
            }
        }
        return true;
    }

    private static (int X, int Y) Cell(JsonElement value) =>
        (value.GetProperty("x").GetInt32(), value.GetProperty("y").GetInt32());

    private static bool Point(JsonElement value) => Integer(value, "x", 0, 19) && Integer(value, "y", 0, 9);
}
