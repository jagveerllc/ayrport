using System.Text.RegularExpressions;

namespace Ayrport.Api.Mcp;

/// <summary>
/// The SDK for pages from a chat that load it: an assistant can write a page that uses the SDK without having the file.
/// </summary>
internal static partial class WorkSdk
{
    private const string FileName = "ayrport.v2.js";
    private static readonly Uri Package = new("https://work.invalid/");

    internal static readonly string Script = Read();

    /// <summary>Where a page of the package loads the SDK from.</summary>
    internal static IEnumerable<string> PathsIn(WorkFile page)
    {
        var address = new Uri(Package, string.Join('/', page.Path.Split('/').Select(Uri.EscapeDataString)));
        return ScriptSource().Matches(page.Content)
            .Select(script => script.Groups.Values.Skip(1).First(group => group.Success).Value)
            .Select(source => Uri.TryCreate(address, source, out var url) && Package.IsBaseOf(url)
                ? Uri.UnescapeDataString(url.AbsolutePath)[1..] : "")
            .Where(path => path.Split('/')[^1] == FileName);
    }

    private static string Read()
    {
        using var reader = new StreamReader(typeof(WorkSdk).Assembly.GetManifestResourceStream(FileName)!);
        return reader.ReadToEnd();
    }

    // The page is untrusted: without backtracking, no page takes longer than its length.
    [GeneratedRegex("""<script\s(?:[^>]*\s)?src\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+))""",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptSource();
}
