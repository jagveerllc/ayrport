using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Application.Works;

/// <summary>Small structural checks shared by the versioned kits. Unknown and duplicate fields are rejected.</summary>
internal static class ProjectJson
{
    private const long Safe = 9_007_199_254_740_991;

    internal static bool Challenge(JsonElement value) =>
        value.TryGetProperty("challenge", out var challenge) && Fields(challenge, "slug", "objective", "seconds", "level") &&
        Integer(challenge, "seconds") && Line(challenge, "slug", 64) && Line(challenge, "objective", 200) &&
        Reference(challenge, "level");

    internal static bool PlayableChallenge(JsonElement project)
    {
        var challenge = project.GetProperty("challenge");
        return GameletDeclaration.IsSlug(Text(challenge, "slug")) && Integer(challenge, "seconds", 5, 120) &&
            !string.IsNullOrWhiteSpace(Text(challenge, "objective")) &&
            project.GetProperty("levels").EnumerateArray().Any(l => Text(l, "id") == Text(challenge, "level"));
    }

    internal static bool Fields(JsonElement value, params string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var remaining = fields.ToHashSet(StringComparer.Ordinal);
        return value.EnumerateObject().All(property => remaining.Remove(property.Name)) && remaining.Count == 0;
    }

    internal static bool Line(JsonElement value, string name, int max) => Text(value, name) is { } line &&
        line.Length <= max && !line.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029');

    internal static bool Id(string id) => id.Length is >= 1 and <= 32 && char.IsAsciiLetterLower(id[0]) &&
        id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    internal static bool Reference(JsonElement value, string name) =>
        Text(value, name) is { } id && (id == "" || Id(id));

    internal static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    internal static bool Integer(JsonElement value, string name, long min = -Safe, long max = Safe) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) &&
        field.ValueKind == JsonValueKind.Number && field.TryGetInt64(out var n) && n >= min && n <= max;

    internal static bool Array(JsonElement value, string name, int min, int max, Func<JsonElement, bool> valid, bool ids = true)
    {
        if (!value.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array ||
            array.GetArrayLength() < min || array.GetArrayLength() > max) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return array.EnumerateArray().All(item =>
            (!ids || Text(item, "id") is { } id && Id(id) && seen.Add(id)) && valid(item));
    }
}
