using System.Text.Json;
using static Ayrport.Application.Works.ProjectJson;

namespace Ayrport.Application.Works;

/// <summary>Ember v1 uses metres along a course and decimetres across each lane.</summary>
internal static class EmberProject
{
    public const string Compiler = "ember-v1";
    private const string Art = "a60ad941c11e3282b0082b41eb44ddf4ffc9f47683eef4c164c8cac1f338de88";

    public static bool Valid(JsonElement project) =>
        Fields(project, "format", "kit", "simulation", "seed", "progression", "assets", "bindings", "challenge", "levels") &&
        Text(project, "format") == "game/project.v1" && Text(project, "kit") == Compiler &&
        Text(project, "progression") == "course.v1" && Integer(project, "simulation", 1, 1) &&
        Integer(project, "seed") &&
        project.TryGetProperty("assets", out var assets) && Fields(assets, "art") && Text(assets, "art") == Art &&
        project.TryGetProperty("bindings", out var keys) && Fields(keys, "left", "right", "brake", "restart") &&
        Text(keys, "left") == "ArrowLeft" && Text(keys, "right") == "ArrowRight" &&
        Text(keys, "brake") == "Space" && Text(keys, "restart") == "KeyR" &&
        Challenge(project) && Array(project, "levels", 1, 8, Level);

    private static bool Level(JsonElement level) =>
        Fields(level, "id", "name", "hint", "grip", "acceleration", "camera", "assist", "controls", "points",
            "markers", "fork", "clean", "gold") &&
        Line(level, "name", 40) && Line(level, "hint", 140) &&
        Text(level, "camera") is "chase" or "steady" && Text(level, "controls") is "one-thumb" or "buttons" &&
        Flag(level, "assist") && Flag(level, "clean") &&
        Integer(level, "grip") && Integer(level, "acceleration") && Integer(level, "gold") &&
        Array(level, "points", 2, 32, p => Fields(p, "id", "x", "y", "z") &&
            Integer(p, "x") && Integer(p, "y") && Integer(p, "z")) &&
        Array(level, "markers", 0, 48, m => Fields(m, "id", "kind", "x", "z", "width", "swing", "period") &&
            Text(m, "kind") is "gate" or "checkpoint" or "hazard" or "pickup" &&
            Integer(m, "z") && Integer(m, "x") && Integer(m, "width") && Integer(m, "swing") && Integer(m, "period")) &&
        level.TryGetProperty("fork", out var fork) && (fork.ValueKind == JsonValueKind.Null ||
            Fields(fork, "start", "end", "rise") && Integer(fork, "start") && Integer(fork, "end") && Integer(fork, "rise"));

    private static bool Flag(JsonElement o, string name) => o.GetProperty(name).ValueKind is JsonValueKind.True or JsonValueKind.False;

    public static bool Buildable(JsonElement project)
    {
        if (!Valid(project) || !Integer(project, "seed", 0, uint.MaxValue)) return false;
        return PlayableChallenge(project) && project.GetProperty("levels").EnumerateArray().All(Playable);
    }

    // Read only after structural validation. Safe integers leave headroom for differences and products.
    private static long Number(JsonElement o, string name) => o.GetProperty(name).GetInt64();

    private static bool Playable(JsonElement level)
    {
        if (string.IsNullOrWhiteSpace(Text(level, "name")) || !Integer(level, "grip", 1, 10) ||
            !Integer(level, "acceleration", 1, 10) || !Integer(level, "gold", 5, 120)) return false;
        var points = level.GetProperty("points");
        if (Number(points[0], "z") != 0) return false;
        var finish = Number(points[points.GetArrayLength() - 1], "z");
        if (finish is < 80 or > 1000) return false;
        for (var i = 0; i < points.GetArrayLength(); i++)
        {
            var p = points[i];
            if (!Integer(p, "x", -24, 24) || !Integer(p, "y", -200, 0)) return false;
            if (i == 0) continue;
            var prior = points[i - 1];
            var run = Number(p, "z") - Number(prior, "z");
            var descent = Number(prior, "y") - Number(p, "y");
            if (run < 20 || Math.Abs(Number(p, "x") - Number(prior, "x")) * 2 > run || Math.Abs(descent) * 3 > run)
                return false;
        }
        var fork = level.GetProperty("fork");
        if (fork.ValueKind != JsonValueKind.Null && (Number(fork, "start") < 20 || Number(fork, "end") > finish - 20 ||
            Number(fork, "end") - Number(fork, "start") < 40 || !Integer(fork, "rise", 1, 8))) return false;
        return Route(level.GetProperty("markers"), finish, fork);
    }

    private static bool Route(JsonElement markers, long finish, JsonElement fork)
    {
        long prior = 0, gateX = 0, gateZ = 0, gateWidth = 0;
        foreach (var marker in markers.EnumerateArray())
        {
            var x = Number(marker, "x");
            var z = Number(marker, "z");
            var width = Number(marker, "width");
            var swing = Number(marker, "swing");
            var kind = Text(marker, "kind");
            if (z < prior + 5 || z > finish - 5 || width is < 8 or > 80 || swing < 0 ||
                2 * Math.Abs(x) + width + 2 * swing > 80 || !Integer(marker, "period", 60, 360) ||
                (kind == "hazard" ? width > 40 : swing != 0)) return false;
            if (fork.ValueKind != JsonValueKind.Null && z >= Number(fork, "start") && z <= Number(fork, "end") &&
                (kind == "gate" || 2 * Math.Abs(x) < width + 2 * swing)) return false;
            if (kind == "gate")
            {
                if (2 * Math.Abs(x - gateX) > (z - gateZ) * 12 + gateWidth + width) return false;
                (gateX, gateZ, gateWidth) = (x, z, width);
            }
            prior = z;
        }
        return gateZ > 0;
    }
}
