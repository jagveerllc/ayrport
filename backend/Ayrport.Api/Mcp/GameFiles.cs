using System.IO.Compression;
using System.Text;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using ModelContextProtocol;

namespace Ayrport.Api.Mcp;

public sealed record GameFile(string Path, string Content);

internal static class GameFiles
{
    private const int MaxFiles = 96;
    private const int MaxBytes = 1024 * 1024;
    /// <summary>In how many places a release gets the SDK. Pages in one folder share a copy.</summary>
    internal const int MaxSdkCopies = 4;

    // Only files provided explicitly in the tool arguments. Never resolve paths or fetch URLs.
    // The standard isolated processor still validates the complete package before it can be used.
    /// <summary>The files of the release: what was sent, the declaration and the SDK where pages load it. Nothing is packed yet.</summary>
    internal static GameFile[] Complete(GameFile[] files)
    {
        if (files is not { Length: >= 1 and <= MaxFiles }) throw TooMany();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var path = file?.Path ?? "";
            if (PackagePath.Refusal(path) is { } refusal)
                throw new McpException(PackageRejections.Explain(refusal, PackagePath.Shown(path)));
            if (!paths.Add(path) || file!.Content == null || file.Content.Contains('\0') ||
                Path.GetExtension(path).ToLowerInvariant() is not (".html" or ".css" or ".js" or ".mjs" or ".json" or ".txt" or ".svg"))
                throw new McpException("Use unique relative paths and UTF-8 web files. For other assets upload a ZIP.");
        }
        CheckSize(files);
        if (!files.Any(f => f.Path == "index.html" && !string.IsNullOrWhiteSpace(f.Content)))
            throw new McpException("Include a non-empty index.html at the root.");
        var added = new List<GameFile>();
        if (!paths.Contains(GamePackageManifest.FileName))
            added.Add(new(GamePackageManifest.FileName, ArtifactOutput.DefaultManifest));
        var sdk = files.Where(file => file.Path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)).SelectMany(GameSdk.PathsIn)
            .Where(paths.Add).Take(MaxSdkCopies + 1).ToArray();
        if (sdk.Length > MaxSdkCopies)
            throw new McpException($"Load the SDK from at most {MaxSdkCopies} places. Pages can share one copy, such as ../ayrport.v2.js.");
        added.AddRange(sdk.Select(path => new GameFile(path, GameSdk.Script)));
        files = [.. files, .. added];
        if (files.Length > MaxFiles) throw TooMany();
        CheckSize(files);
        return files;
    }

    internal static MemoryStream Pack(GameFile[] files)
    {
        var result = new MemoryStream();
        using (var archive = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                using var stream = archive.CreateEntry(file.Path, CompressionLevel.NoCompression).Open();
                stream.Write(Encoding.UTF8.GetBytes(file.Content));
            }
        }
        result.Position = 0;
        return result;
    }

    private static void CheckSize(GameFile[] files)
    {
        if (files.Sum(file => (long)Encoding.UTF8.GetByteCount(file.Content)) > MaxBytes)
            throw new McpException("Upload a ZIP for releases larger than 1 MiB, the SDK included.");
    }

    private static McpException TooMany() => new($"Include 1–{MaxFiles} text files, the declaration and the SDK included. Use a ZIP for larger releases.");
}
