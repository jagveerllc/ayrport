using System.Text.Json;
using Ayrport.Format;

namespace Ayrport.Application.Works;

/// <summary>
/// The files of a project that become the work. Of one that is built, that is what the build made, its <c>ayr.json</c> and the
/// files which that names, such as the cover. What a build starts from and its settings stay private.
/// </summary>
public static class ArtifactOutput
{
    private const string Built = "dist/";

    public static IEnumerable<(string Path, JsonElement File)> Files(JsonElement project)
    {
        var files = project.GetProperty("files").EnumerateArray()
            .Select(file => (Path: file.GetProperty("path").GetString()!, File: file)).ToArray();
        if (project.GetProperty("recipe").GetString() == "static-v1") return files;

        var contents = files.Where(file => file.Path == ArtifactProject.Contents).ToArray();
        var built = files.Where(file => file.Path.StartsWith(Built, StringComparison.Ordinal))
            .Select(file => (Path: file.Path[Built.Length..], file.File))
            .Where(file => file.Path != ArtifactProject.Contents).ToArray();
        if (contents.Length == 0 || built.Length == 0) return contents.Concat(built);
        var named = contents[0].File.TryGetProperty("text", out var text) ? AyrPack.FilesNamed(text.GetString()!) : new HashSet<string>();
        var made = built.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return contents.Concat(built).Concat(files.Where(file => named.Contains(file.Path) && !made.Contains(file.Path) &&
            file.Path != ArtifactProject.Contents && !file.Path.StartsWith(Built, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>It says what it is, and there is something of it besides that.</summary>
    public static bool Ready(JsonElement project)
    {
        if (ArtifactProject.CompilerFor(project) is null) return false;
        var (says, more) = (false, false);
        foreach (var (path, file) in Files(project))
            if (path != ArtifactProject.Contents) more = true;
            else says = file.TryGetProperty("text", out var text) && !string.IsNullOrWhiteSpace(text.GetString());
        return says && more;
    }
}
