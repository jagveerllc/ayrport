using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Ayrport.Application.Publishing;

namespace Ayrport.Processor;

/// <summary>
/// Gives a release the game SDK when its page loads it and the package doesn't have it: an assistant can write a game that
/// uses the SDK without having the file. A copy in the package stays as it is.
/// </summary>
internal static class GameSdk
{
    private const string FileName = "ayrport.v2.js";

    /// <summary>The SDK's script comes before the game's own, so it is near the start even of a page with everything inline.</summary>
    private const int MaxPageCharacters = 4 * 1024 * 1024;

    // The page is untrusted: without backtracking, no page takes longer than its length.
    private static readonly Regex Script = new("""<script\s(?:[^>]*\s)?src\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+))""",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Uri GameHost = new("https://game.invalid/");

    /// <summary>Writes the SDK where the page looks for it. Null when the release needs nothing or has no room.</summary>
    internal static async Task<ProcessedFile?> AddAsync(string release, string entryPoint, IReadOnlyCollection<ProcessedFile> files,
        CancellationToken ct)
    {
        using var content = new MemoryStream();
        await using (var sdk = typeof(GameSdk).Assembly.GetManifestResourceStream(FileName)!) await sdk.CopyToAsync(content, ct);
        if (files.Count >= GamePackageInspector.MaxFiles ||
            files.Sum(file => file.Bytes) > GamePackageInspector.MaxExpandedBytes - content.Length ||
            await PathAsync(Path.Combine(release, entryPoint), ct) is not { } path || files.Any(file => Collides(file.Path, path)))
            return null;
        var destination = Path.Combine(release, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllBytesAsync(destination, content.ToArray(), ct);
        return new(path, content.Length, Convert.ToHexStringLower(SHA256.HashData(content.ToArray())));
    }

    /// <summary>The path in the package that the page loads the SDK from, or null when it doesn't.</summary>
    private static async Task<string?> PathAsync(string page, CancellationToken ct)
    {
        using var reader = new StreamReader(page);
        var text = new char[Math.Min(new FileInfo(page).Length, MaxPageCharacters)];
        var length = await reader.ReadBlockAsync(text, ct);
        return Script.Matches(new string(text, 0, length))
            .Select(script => PathOf(script.Groups.Values.Skip(1).First(group => group.Success).Value))
            .FirstOrDefault(path => path is not null);
    }

    private static string? PathOf(string address)
    {
        if (!Uri.TryCreate(GameHost, address, out var url) || !GameHost.IsBaseOf(url)) return null;
        var path = Uri.UnescapeDataString(url.AbsolutePath)[1..];
        return path.Split('/')[^1] == FileName && PackagePath.IsSafe(path) && GamePackageInspector.ReservedPath([path]) is null ? path : null;
    }

    /// <summary>The same path in any case, or one of them is a folder of the other.</summary>
    private static bool Collides(string file, string path) =>
        file.Equals(path, StringComparison.OrdinalIgnoreCase) ||
        file.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(file + "/", StringComparison.OrdinalIgnoreCase);
}
