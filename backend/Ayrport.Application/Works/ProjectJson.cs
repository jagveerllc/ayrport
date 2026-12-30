using System.Text.Json;

namespace Ayrport.Application.Works;

/// <summary>Checks for the artifact project envelope. Unknown and duplicate fields are rejected.</summary>
internal static class ProjectJson
{
    internal static bool Fields(JsonElement value, params string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var remaining = fields.ToHashSet(StringComparer.Ordinal);
        return value.EnumerateObject().All(property => remaining.Remove(property.Name)) && remaining.Count == 0;
    }

    internal static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString() : null;
}
