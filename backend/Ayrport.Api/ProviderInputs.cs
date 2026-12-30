using System.Text.RegularExpressions;

namespace Ayrport.Api;

internal static partial class ProviderInputs
{
    [GeneratedRegex(@"(?:-----BEGIN [A-Z ]*PRIVATE KEY-----|\b(?:api[_-]?key|(?:client[_-]?)?secret|password|authorization|(?:auth|access)[_-]?token)[""']?\s*[:=]\s*\S+|(?:sk-|ghp_)[a-zA-Z0-9_-]{16,})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex LooksPrivate();

    internal static bool Sensitive(string text) => LooksPrivate().IsMatch(text);
}
