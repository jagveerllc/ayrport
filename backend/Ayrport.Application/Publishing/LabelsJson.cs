using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ayrport.Application.Publishing;

/// <summary>
/// A title's labels in JSON: one property for each type, with its value, or <c>true</c> or <c>false</c> for a yes or no
/// (<c>{"style":"illustrated","multiplayer":false}</c>). The server and the database write each as <c>type:value</c>.
/// </summary>
public sealed class LabelsJson : JsonConverter<IReadOnlyList<string>>
{
    public static Dictionary<string, object> Write(IEnumerable<string> labels) =>
        labels.Select(label => label.Split(':', 2)).ToDictionary(label => label[0],
            label => label[1] is "true" or "false" ? (object)(label[1] == "true") : label[1]);

    /// <summary>A value of another sort, such as a number, is read as a label that no type has.</summary>
    public static string[] Read(Dictionary<string, JsonElement> labels) => [.. labels.Select(label =>
        $"{label.Key}:{(label.Value.ValueKind == JsonValueKind.String ? label.Value.GetString() : label.Value.GetRawText())}")];

    public override IReadOnlyList<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        Read(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ref reader, options)!);

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<string> value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, Write(value), options);
}
