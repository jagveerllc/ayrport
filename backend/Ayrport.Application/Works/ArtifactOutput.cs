using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Application.Works;

/// <summary>A static build publishes exactly the files in the approved project, including the manifest.</summary>
public static class ArtifactOutput
{
    // Same bytes as tools/artifacts/artifact.py. No other file is inferred during a build.
    public const string DefaultManifest = """{"schemaVersion":3,"runtime":"web","entrypoint":"index.html"}""" + "\n";

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // Only generated output is public for managed recipes. Source and build settings stay private.
    public static IEnumerable<(string Path, JsonElement File)> Files(JsonElement project)
    {
        var managed = project.GetProperty("recipe").GetString() != "static-v1";
        foreach (var file in project.GetProperty("files").EnumerateArray())
        {
            var path = file.GetProperty("path").GetString()!;
            if (!managed) yield return (path, file);
            else if (path.StartsWith("dist/", StringComparison.Ordinal)) yield return (path[5..], file);
        }
    }

    public static bool Ready(JsonElement project) => ArtifactProject.CompilerFor(project) != null &&
        Files(project).Any(entry => entry.Path == "index.html" && entry.File.TryGetProperty("text", out var page) &&
            !string.IsNullOrWhiteSpace(page.GetString()));

    public static bool Matches(string compiler, string content, IReadOnlyList<ProcessedFile> inventory)
    {
        using var project = JsonDocument.Parse(content);
        if (!Ready(project.RootElement) || compiler != ArtifactProject.CompilerFor(project.RootElement) + "/full")
            return false;

        var files = Files(project.RootElement).ToArray();
        var expected = inventory.ToDictionary(file => file.Path, file => file.Sha256, StringComparer.Ordinal);
        if (!files.Any(file => file.Path == WorkPackageManifest.FileName) &&
            (!expected.Remove(WorkPackageManifest.FileName, out var generated) || generated != Hash(DefaultManifest)))
            return false;
        foreach (var (path, file) in files)
        {
            if (!expected.Remove(path, out var hash)) return false;
            var source = file.TryGetProperty("sha256", out var binary)
                ? binary.GetString()
                : Hash(file.GetProperty("text").GetString()!);
            if (source != hash) return false;
        }
        return expected.Count == 0;
    }
}
