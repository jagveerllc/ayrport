using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ayrport.Format;

namespace Ayrport.Application.Publishing;

/// <summary>Which names the files of a work can have, for everything that reads, stores or serves one.</summary>
public static partial class PackagePath
{
    /// <summary>Characters. The format allows 240 bytes.</summary>
    public const int MaxLength = 240;

    /// <summary>
    /// Why a work can't have a file of this name: <see cref="PackageRejections.PrivateFile"/>,
    /// <see cref="PackageRejections.Refused"/>, or null when it can.
    /// </summary>
    public static string? Refusal(string path) =>
        IsPrivate(path) ? PackageRejections.PrivateFile : AyrFile.Allows(path) ? null : PackageRejections.Refused;

    /// <summary>A name that keys, passwords, databases, source maps or development folders have.</summary>
    public static bool IsPrivate(string path)
    {
        var names = path.Split('/');
        return names.Any(PrivateName().IsMatch) || IsCredential(names[^1]);
    }

    private static bool IsVisible(Rune c) => Rune.GetUnicodeCategory(c) is not (UnicodeCategory.Control or
        UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or
        UnicodeCategory.SpaceSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned);

    /// <summary>A path or a place in an untrusted file as a message may show it: one line, short, and with a mark for what can't be seen.</summary>
    public static string Shown(string path) => string.Concat(
        (path.Length > MaxShown ? "…" + path[^(MaxShown - 1)..] : path).EnumerateRunes()
            .Select(c => (c.Value == ' ' || IsVisible(c) ? c : Rune.ReplacementChar).ToString()));

    public const int MaxShown = 200;

    [GeneratedRegex(@"\A(?:\.env(?:\..*)?|\.git|\.ssh|\.npmrc|node_modules|id_rsa|id_ed25519|id_ecdsa|thumbs\.db|__macosx)\z|\.(?:pem|key|p12|pfx|kdbx|jks|keystore|sqlite3?|tfstate|(?:js|mjs|css)\.map)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PrivateName();

    private static bool IsCredential(string name) =>
        (!name.Contains('.') || Path.GetExtension(name).ToLowerInvariant() is ".json" or ".txt" or ".yaml" or ".yml" or ".ini" or ".env") &&
        Credentials().IsMatch(name);

    [GeneratedRegex(@"(?:\A|[-_.])(?:creds|credentials?|secrets?|service[-_]?account|private[-_]?key|env)(?:\z|[-_.])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Credentials();
}
