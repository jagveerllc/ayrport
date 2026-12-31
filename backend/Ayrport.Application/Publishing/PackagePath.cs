using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Ayrport.Application.Publishing;

/// <summary>Which paths a release may hold, for everything that reads, stores or serves one.</summary>
public static partial class PackagePath
{
    public const int MaxLength = 512;

    /// <summary>In UTF-8: a bucket's object name holds 1,024 bytes, the release's own prefix included.</summary>
    public const int MaxBytes = 900;

    /// <summary>One name of the path in UTF-8, as file systems allow.</summary>
    public const int MaxNameBytes = 255;

    public static bool IsSafe(string path, bool directory = false)
    {
        if (string.IsNullOrEmpty(path) || path.Length > MaxLength || Encoding.UTF8.GetByteCount(path) > MaxBytes ||
            path.StartsWith('/') || !path.EnumerateRunes().All(IsAllowed))
            return false;
        if (directory && path.EndsWith('/')) path = path[..^1];
        if (path.EndsWith('/')) return false;
        return path.Split('/').All(name => name is not ("" or "." or "..") &&
            Encoding.UTF8.GetByteCount(name) <= MaxNameBytes);
    }

    /// <summary>
    /// Letters of every language, digits and most punctuation. Not what an address or a file system reads as something else,
    /// and nothing that can't be seen or that reorders the text around it.
    /// </summary>
    private static bool IsAllowed(Rune c) => c.Value == ' ' ||
        c != Rune.ReplacementChar && !(c.IsAscii && "<>:\"|?*\\#%".Contains((char)c.Value)) && IsVisible(c);

    private static bool IsVisible(Rune c) => Rune.GetUnicodeCategory(c) is not (UnicodeCategory.Control or
        UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or
        UnicodeCategory.SpaceSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned);

    /// <summary>
    /// Why a release can't hold <paramref name="path"/>: <see cref="PackageRejections.PrivateFile"/>,
    /// <see cref="PackageRejections.UnsafePath"/>, or null when it can.
    /// </summary>
    public static string? Refusal(string path)
    {
        var names = path.Split('/');
        if (names.Any(PrivateName().IsMatch) || IsCredential(names[^1])) return PackageRejections.PrivateFile;
        return !IsSafe(path) || names.Any(name => name[0] is '.' or ' ' || name[^1] is '.' or ' ')
            ? PackageRejections.UnsafePath : null;
    }

    /// <summary>A path of an untrusted package as a message may show it: one line, short, and with a mark for what can't be seen.</summary>
    public static string Shown(string path) => string.Concat(
        (path.Length > MaxShown ? "…" + path[^(MaxShown - 1)..] : path).EnumerateRunes()
            .Select(c => (c.Value == ' ' || IsVisible(c) ? c : Rune.ReplacementChar).ToString()));

    public const int MaxShown = 200;

    [GeneratedRegex(@"\A(?:\.env(?:\..*)?|\.git|\.ssh|\.npmrc|node_modules|id_rsa|id_ed25519|id_ecdsa|thumbs\.db|__macosx|ayrport-(?:desktop-)?upload\.py)\z|\.(?:pem|key|p12|pfx|kdbx|jks|keystore|sqlite3?|tfstate|(?:js|mjs|css)\.map)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PrivateName();

    private static bool IsCredential(string name) =>
        (!name.Contains('.') || Path.GetExtension(name).ToLowerInvariant() is ".json" or ".txt" or ".yaml" or ".yml" or ".ini" or ".env") &&
        Credentials().IsMatch(name);

    [GeneratedRegex(@"(?:\A|[-_.])(?:creds|credentials?|secrets?|service[-_]?account|private[-_]?key|env)(?:\z|[-_.])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Credentials();
}
