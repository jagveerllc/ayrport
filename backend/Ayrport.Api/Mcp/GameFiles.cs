using System.IO.Compression;
using System.Text;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using ModelContextProtocol;

namespace Ayrport.Api.Mcp;

public sealed record GameFile(string Path, string Content);

internal static class GameFiles
{
    // Only files provided explicitly in the tool arguments. Never resolve paths or fetch URLs.
    // The standard isolated processor still validates the complete package before it can be used.
    internal static MemoryStream Pack(GameFile[] files)
    {
        if (files is not { Length: >= 1 and <= 96 })
            throw new McpException("Include 1–96 text files. Use a ZIP for larger releases.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bytes = 0;
        foreach (var file in files)
        {
            var path = file?.Path ?? "";
            if (PackagePath.Refusal(path) is { } refusal)
                throw new McpException(PackageRejections.Explain(refusal, PackagePath.Shown(path)));
            if (!paths.Add(path) || file!.Content == null || file.Content.Contains('\0') ||
                Path.GetExtension(path).ToLowerInvariant() is not (".html" or ".css" or ".js" or ".mjs" or ".json" or ".txt" or ".svg"))
                throw new McpException("Use unique relative paths and UTF-8 web files. For other assets upload a ZIP.");
            bytes += Encoding.UTF8.GetByteCount(file.Content);
            if (bytes > 1024 * 1024) throw new McpException("Upload a ZIP for releases larger than 1 MiB.");
        }
        if (!files.Any(f => f.Path == "index.html" && !string.IsNullOrWhiteSpace(f.Content)))
            throw new McpException("Include a non-empty index.html at the root.");
        if (!paths.Contains(GamePackageManifest.FileName))
            files = [.. files, new(GamePackageManifest.FileName, ArtifactOutput.DefaultManifest)];
        foreach (var path in files.Where(file => file.Path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)).SelectMany(GameSdk.PathsIn).ToArray())
            if (paths.Add(path)) files = [.. files, new(path, GameSdk.Script)];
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
}
