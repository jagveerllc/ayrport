using System.Text;
using System.Text.Json;

namespace Ayrport.Application.Common;

/// <summary>JSON that a work sent. Its strings can hold half of an emoji, which no other program can read.</summary>
public static class WorkJson
{
    /// <summary>
    /// Whether every text in <paramref name="value"/>, names of members included, is whole: JavaScript can write half of a
    /// surrogate pair as an escape, and the same text couldn't be given back.
    /// </summary>
    public static bool IsWhole(JsonElement value)
    {
        try
        {
            return value.ValueKind switch
            {
                JsonValueKind.Object => value.EnumerateObject().All(member => member.Name is not null && IsWhole(member.Value)),
                JsonValueKind.Array => value.EnumerateArray().All(IsWhole),
                JsonValueKind.String => value.GetString() is not null,
                _ => true
            };
        }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>The size of a value as it was sent.</summary>
    public static int Bytes(JsonElement value) => Encoding.UTF8.GetByteCount(value.GetRawText());

    /// <summary>How many characters a text has, as Unicode counts them: 😀 is one.</summary>
    public static int Characters(string text) => text.EnumerateRunes().Count();
}
