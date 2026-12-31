using System.Text.Json;
using System.Text.Unicode;

namespace Ayrport.Format;

/// <summary>JSON with one reading (LIST-1): what a lenient program repairs or reads its own way is refused.</summary>
internal static class StrictJson
{
    /// <summary>The largest list. Whoever reads one checks it before the bytes are in memory.</summary>
    public const int MaxBytes = 1024 * 1024;

    private const int MaxDepth = 32;

    /// <summary>The one object in <paramref name="json"/>.</summary>
    /// <param name="rule">The rule that says that this file keeps to LIST-1.</param>
    public static JsonElement Parse(ReadOnlySpan<byte> json, string rule, string file)
    {
        // System.Text.Json looks at the bytes of a text only when somebody asks for it.
        if (!Utf8.IsValid(json))
            throw AyrException.Refuse(rule, "The list isn't UTF-8.", file);
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = MaxDepth });
            while (reader.Read())
                if (reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName && reader.ValueIsEscaped)
                    reader.GetString(); // throws for half of a surrogate pair
            var root = JsonElement.Parse(json, new JsonDocumentOptions
                { MaxDepth = MaxDepth, AllowDuplicateProperties = false });
            if (root.ValueKind == JsonValueKind.Object)
                return root;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { }
        throw AyrException.Refuse(rule, "The list isn't one JSON object without repeated members.", file);
    }
}
