using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ayrport.Application.Common;

/// <summary>
/// JSON that a game sent, answered as the text it sent. A JavaScript string can hold half of an emoji, which JSON text
/// carries as an escape (<c>\ud83c</c>). <see cref="JsonElement"/> reads such text, but throws when it is written,
/// compared or read as a string. The app's own bodies refuse a member sent twice, and that check can't read such a name.
/// </summary>
public sealed class GameJsonConverter : JsonConverter<JsonElement>
{
    public override JsonElement Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        JsonElement.ParseValue(ref reader);

    public override void Write(Utf8JsonWriter writer, JsonElement value, JsonSerializerOptions options) =>
        GameJson.Write(writer, value);
}

public static class GameJson
{
    /// <summary>Writes <paramref name="value"/>, which has been parsed, as its own text.</summary>
    public static void Write(Utf8JsonWriter writer, JsonElement value) =>
        writer.WriteRawValue(JsonMarshal.GetRawUtf8Value(value), skipInputValidation: true);

    /// <summary>How many UTF-16 code units the JSON string <paramref name="value"/> has, as JavaScript counts them.</summary>
    public static int TextLength(JsonElement value)
    {
        var raw = value.GetRawText().AsSpan()[1..^1];
        var length = 0;
        for (var i = 0; i < raw.Length; i++, length++)
            if (raw[i] == '\\')
                i += raw[i + 1] == 'u' ? 5 : 1;
        return length;
    }
}
