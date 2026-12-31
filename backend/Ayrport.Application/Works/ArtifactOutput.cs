using System.Text.Json;

namespace Ayrport.Application.Works;

/// <summary>The files of a project that become the work. What a build starts from and its settings stay private.</summary>
public static class ArtifactOutput
{
    private const string Built = "dist/";

    public static IEnumerable<(string Path, JsonElement File)> Files(JsonElement project)
    {
        var managed = project.GetProperty("recipe").GetString() != "static-v1";
        foreach (var file in project.GetProperty("files").EnumerateArray())
        {
            var path = file.GetProperty("path").GetString()!;
            if (!managed || path == ArtifactProject.Contents) yield return (path, file);
            else if (path.StartsWith(Built, StringComparison.Ordinal) && path[Built.Length..] != ArtifactProject.Contents)
                yield return (path[Built.Length..], file);
        }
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
