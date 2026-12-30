using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Application.Works;

/// <summary>A static build publishes exactly the files in the approved project, including the manifest.</summary>
public static class ArtifactOutput
{
    // Same bytes as tools/artifacts/artifact.py. No other file is inferred during a build.
    private const string DefaultManifest = """{"schemaVersion":3,"runtime":"web","entrypoint":"index.html"}""" + "\n";

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static bool Matches(string compiler, string content, IReadOnlyList<ProcessedFile> inventory)
    {
        using var project = JsonDocument.Parse(content);
        if (compiler != "static-v1/full" || ArtifactProject.CompilerFor(project.RootElement) != "static-v1")
            return false;

        var files = project.RootElement.GetProperty("files");
        var expected = inventory.ToDictionary(file => file.Path, file => file.Sha256, StringComparer.Ordinal);
        if (!files.EnumerateArray().Any(file => file.GetProperty("path").GetString() == GamePackageManifest.FileName) &&
            (!expected.Remove(GamePackageManifest.FileName, out var generated) || generated != Hash(DefaultManifest)))
            return false;
        foreach (var file in files.EnumerateArray())
        {
            if (!expected.Remove(file.GetProperty("path").GetString()!, out var hash)) return false;
            var source = file.TryGetProperty("sha256", out var binary)
                ? binary.GetString()
                : Hash(file.GetProperty("text").GetString()!);
            if (source != hash) return false;
        }
        return expected.Count == 0;
    }
}
