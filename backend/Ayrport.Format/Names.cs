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

    /// <summary>
    /// What .NET knows beyond Unicode 15.1, whose characters are the only ones allowed: the new ones of 16.0. Without them,
    /// a name could be right here and wrong in a reader that has exactly the tables of the specification.
    /// </summary>
    private static readonly (int First, int Last)[] Newer =
    [
        (0x897, 0x897), (0x1B4E, 0x1B4F), (0x1B7F, 0x1B7F), (0x1C89, 0x1C8A), (0x2427, 0x2429), (0x31E4, 0x31E5),
        (0xA7CB, 0xA7CD), (0xA7DA, 0xA7DC), (0x105C0, 0x105F3), (0x10D40, 0x10D65), (0x10D69, 0x10D85), (0x10D8E, 0x10D8F),
        (0x10EC2, 0x10EC4), (0x10EFC, 0x10EFC), (0x11380, 0x11389), (0x1138B, 0x1138B), (0x1138E, 0x1138E),
        (0x11390, 0x113B5), (0x113B7, 0x113C0), (0x113C2, 0x113C2), (0x113C5, 0x113C5), (0x113C7, 0x113CA),
        (0x113CC, 0x113D5), (0x113D7, 0x113D8), (0x113E1, 0x113E2), (0x116D0, 0x116E3), (0x11BC0, 0x11BE1),
        (0x11BF0, 0x11BF9), (0x11F5A, 0x11F5A), (0x13460, 0x143FA), (0x16100, 0x16139), (0x16D40, 0x16D79),
        (0x18CFF, 0x18CFF), (0x1CC00, 0x1CCF9), (0x1CD00, 0x1CEB3), (0x1E5D0, 0x1E5FA), (0x1E5FF, 0x1E5FF),
        (0x1F8B2, 0x1F8BB), (0x1F8C0, 0x1F8C1), (0x1FA89, 0x1FA89), (0x1FA8F, 0x1FA8F), (0x1FABE, 0x1FABE),
        (0x1FAC6, 0x1FAC6), (0x1FADC, 0x1FADC), (0x1FADF, 0x1FADF), (0x1FAE9, 0x1FAE9), (0x1FBCB, 0x1FBEF),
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

    internal static void CheckOne(string name)
    {
        // Names over 240 bytes are refused where the records are read.
        var parts = name == "META-INF/" ? ["META-INF"] : name.Split('/');
        if (parts.Any(part => part is "" or "." or ".."))
            throw AyrException.Refuse("ZIP-11", "A name isn't a relative path.", name);
        foreach (var character in name.EnumerateRunes())
            if (IsIn(Forbidden, character) || !IsKnown(character))
                throw AyrException.Refuse("ZIP-12", "A name has a character that isn't allowed.", name);
        if (!name.IsNormalized(NormalizationForm.FormC))
            throw AyrException.Refuse("ZIP-12", "A name isn't in Unicode's normal form C.", name);
        foreach (var part in parts)
            if (part[0] == ' ' || part[^1] is ' ' or '.' || Devices.Contains(part.Split('.', 2)[0].TrimEnd(' ')))
                throw AyrException.Refuse("ZIP-13", "A name doesn't work on Windows.", name);
    }

    /// <summary>Whether Unicode 15.1 has the character.</summary>
    internal static bool IsKnown(Rune character) =>
        Rune.GetUnicodeCategory(character) != UnicodeCategory.OtherNotAssigned && !IsIn(Newer, character);

    private static bool IsIn((int First, int Last)[] ranges, Rune character) =>
        ranges.Any(range => character.Value >= range.First && character.Value <= range.Last);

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
