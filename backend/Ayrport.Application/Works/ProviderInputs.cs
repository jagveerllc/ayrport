using System.Text.RegularExpressions;

namespace Ayrport.Application.Works;

/// <summary>What people wrote, before a model of another company reads it.</summary>
public static partial class ProviderInputs
{
    [GeneratedRegex(@"(?:-----BEGIN [A-Z ]*PRIVATE KEY-----|\b(?:api[_-]?key|(?:client[_-]?)?secret|password|authorization|(?:auth|access)[_-]?token)[""']?\s*[:=]\s*\S+|(?:sk-|ghp_)[a-zA-Z0-9_-]{16,})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex LooksPrivate();

    /// <summary>Whether it looks like it holds a key or a password.</summary>
    public static bool Sensitive(string text) => LooksPrivate().IsMatch(text);
}
