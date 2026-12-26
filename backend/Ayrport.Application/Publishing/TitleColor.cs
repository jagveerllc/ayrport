namespace Ayrport.Application.Publishing;

/// <summary>
/// The color that a title's page stands on: its publisher's choice, usually one of its cover. Readers get black or white
/// words on it, whichever is easier to read, so every color works.
/// </summary>
public static class TitleColor
{
    public const int Length = 7;

    /// <summary>The color as it is stored, <c>#rrggbb</c> in lower case. Empty for none; null for one that can't be used.</summary>
    public static string? Read(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var color = value.Trim().ToLowerInvariant();
        return color.Length == Length && color[0] == '#' && color.AsSpan(1).ContainsAnyExcept("0123456789abcdef") is false
            ? color : null;
    }

    /// <summary>As players get it: null for none.</summary>
    public static string? Shown(string? color) => color is { Length: > 0 } ? color : null;
}
