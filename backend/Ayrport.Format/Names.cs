using System.Globalization;
using System.Text;

namespace Ayrport.Format;

/// <summary>
/// The names of the entries (ZIP-11 to ZIP-15): each has to work on every system and as a part of a web address.
/// </summary>
internal static class Names
{
    /// <summary>The names at the root that have a meaning, folded. Only the two folders may be begun by an entry.</summary>
    private static readonly HashSet<string> Reserved = ["mimetype", "ayr.json", "source", "meta-inf", "__ayr"];

    private static readonly HashSet<string> Devices = new(
        ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
            .. from port in new[] { "COM", "LPT" } from digit in "0123456789¹²³" select port + digit],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>The table of ZIP-12, from the first to the last character of each range.</summary>
    private static readonly (int First, int Last)[] Forbidden =
    [
        (0x00, 0x1F), ('"', '#'), ('%', '%'), ('*', '*'), (':', ':'), ('<', '<'), ('>', '?'), ('\\', '\\'), ('|', '|'),
        (0x7F, 0xA0), (0xAD, 0xAD), (0x34F, 0x34F), (0x61C, 0x61C), (0x115F, 0x1160), (0x1680, 0x1680), (0x17B4, 0x17B5),
        (0x180B, 0x180F), (0x2000, 0x200F), (0x2028, 0x202F), (0x205F, 0x206F), (0x2800, 0x2800), (0x3000, 0x3000),
        (0x3164, 0x3164), (0xD800, 0xF8FF), (0xFDD0, 0xFDEF), (0xFE00, 0xFE0F), (0xFEFF, 0xFEFF), (0xFFA0, 0xFFA0),
        (0xFFF0, 0xFFFF), (0x1BCA0, 0x1BCA3), (0x1D173, 0x1D17A), (0xE0000, 0x10FFFF),
    ];

    /// <summary>Checks all names of a file whose first two are <c>mimetype</c> and <c>ayr.json</c>.</summary>
    public static void Check(IReadOnlyList<AyrEntry> entries)
    {
        var folded = new string[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            var name = entries[i].Name;
            CheckOne(name);
            folded[i] = Fold(name);
            if (i >= 2 && Reserved.Contains(folded[i].Split('/', 2)[0]) &&
                !name.StartsWith("source/", StringComparison.Ordinal) &&
                !name.StartsWith("META-INF/", StringComparison.Ordinal))
                throw AyrException.Refuse("ZIP-15", "A name is reserved for something else.", name);
        }

        // Sorted, equal names are neighbors, and what is in a folder follows its name with a slash.
        Array.Sort(folded, StringComparer.Ordinal);
        for (var i = 0; i < folded.Length; i++)
        {
            if (i > 0 && folded[i] == folded[i - 1])
                throw AyrException.Refuse("ZIP-14", "Two names are equal, or differ only in case.", folded[i]);
            var inside = Array.BinarySearch(folded, folded[i] + "/", StringComparer.Ordinal);
            if (inside < 0) inside = ~inside;
            if (inside < folded.Length && folded[inside].StartsWith(folded[i] + "/", StringComparison.Ordinal))
                throw AyrException.Refuse("ZIP-14", "A file has the name of a folder.", folded[i]);
        }
    }

    private static void CheckOne(string name)
    {
        // Names over 240 bytes are refused where the records are read.
        var parts = name == "META-INF/" ? ["META-INF"] : name.Split('/');
        if (parts.Any(part => part is "" or "." or ".."))
            throw AyrException.Refuse("ZIP-11", "A name isn't a relative path.", name);
        foreach (var character in name.EnumerateRunes())
            if (Forbidden.Any(range => character.Value >= range.First && character.Value <= range.Last) ||
                Rune.GetUnicodeCategory(character) == UnicodeCategory.OtherNotAssigned)
                throw AyrException.Refuse("ZIP-12", "A name has a character that isn't allowed.", name);
        if (!name.IsNormalized(NormalizationForm.FormC))
            throw AyrException.Refuse("ZIP-12", "A name isn't in Unicode's normal form C.", name);
        foreach (var part in parts)
            if (part[0] == ' ' || part[^1] is ' ' or '.' || Devices.Contains(part.Split('.', 2)[0].TrimEnd(' ')))
                throw AyrException.Refuse("ZIP-13", "A name doesn't work on Windows.", name);
    }

    /// <summary>
    /// Unicode's simple case folding (status C and S), which .NET doesn't have. For every character of version 15.1 it is
    /// the lower case of the upper case, but Cherokee folds to its upper case, and one ligature to another one.
    /// </summary>
    internal static string Fold(string name)
    {
        var folded = new StringBuilder(name.Length);
        foreach (var character in name.EnumerateRunes())
        {
            var upper = Rune.ToUpperInvariant(character);
            folded.Append((character.Value switch
            {
                0xFB05 => new Rune(0xFB06),
                >= 0x13A0 and <= 0x13FD or >= 0xAB70 and <= 0xABBF => upper,
                _ => Rune.ToLowerInvariant(upper),
            }).ToString());
        }
        return folded.ToString();
    }
}
