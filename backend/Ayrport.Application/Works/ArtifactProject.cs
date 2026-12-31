using System.Text.Json;
using System.Text.RegularExpressions;
using Ayrport.Application.Publishing;

namespace Ayrport.Application.Works;

/// <summary>
/// What somebody writes in Studio: the files of a work, or what a build makes them from. While it is written it may be incomplete.
/// Each binary reference must pin a file on this title.
/// </summary>
public static partial class ArtifactProject
{
    public const string Kit = "artifact-v1";

    /// <summary>What the work says about itself, at the root of the project whatever makes the rest (LIST-1).</summary>
    public const string Contents = "ayr.json";

    public static bool IsArtifact(JsonElement project)
    {
        try { return ProjectJson.Text(project, "kit") == Kit; }
        catch (InvalidOperationException) { return false; }
    }

    public static bool Valid(JsonElement project) => TryRead(project, out _, out _);

    public static bool MatchesFiles(JsonElement project, IReadOnlyList<string>? files) =>
        TryRead(project, out var references, out _) && references.Count == (files?.Count ?? 0) &&
        references.SetEquals(files ?? []);

    /// <summary>What makes a version of it, once there is something to make one of.</summary>
    public static string? CompilerFor(JsonElement project) =>
        TryRead(project, out _, out var compiler) ? compiler : null;

    private static bool TryRead(JsonElement project, out HashSet<string> references, out string? compiler)
    {
        references = new(StringComparer.Ordinal);
        compiler = null;
        try
        {
            if (!IsArtifact(project)) return false;
            if (project.TryGetProperty("starter", out _))
            {
                if (!ProjectJson.Fields(project, "kit", "recipe", "starter", "files") ||
                    ProjectJson.Text(project, "starter") is not { Length: <= 80 } starter ||
                    !Starter().IsMatch(starter)) return false;
            }
            else if (!ProjectJson.Fields(project, "kit", "recipe", "files")) return false;

            var recipe = ProjectJson.Text(project, "recipe");
            if (recipe is not ("static-v1" or "web-v1" or "godot-v1")) return false;
            var start = recipe switch { "godot-v1" => "project.godot", "web-v1" => "index.html", _ => Contents };
            var files = project.GetProperty("files");
            if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() > WorkDrafts.MaxFiles) return false;
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files.EnumerateArray())
            {
                if (ProjectJson.Text(file, "path") is not { Length: > 0 and <= 240 } path ||
                    !AddPath(path, paths, folders)) return false;
                if (ProjectJson.Text(file, "sha256") is { } hash)
                {
                    if (!ProjectJson.Fields(file, "path", "sha256") || !WorkDrafts.IsSha256(hash)) return false;
                    references.Add(hash);
                }
                else
                {
                    if (!ProjectJson.Fields(file, "path", "text") ||
                        ProjectJson.Text(file, "text") is not { } text || text.Contains('\0')) return false;
                    if (path == start && !string.IsNullOrWhiteSpace(text)) compiler = recipe;
                }
            }
            return true;
        }
        catch (InvalidOperationException)
        {
            // JsonElement decodes escaped surrogate pairs lazily when reading field names or text.
            return false;
        }
    }

    private static bool AddPath(string path, HashSet<string> paths, HashSet<string> folders)
    {
        if (!paths.Add(path) || folders.Contains(path)) return false;
        var names = path.Split('/');
        if (PackagePath.Refusal(path) is not null || names.Any(Reserved().IsMatch)) return false;
        for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
        {
            var folder = path[..slash];
            if (paths.Contains(folder) || folders.TryGetValue(folder, out var seen) && folder != seen)
                return false;
            folders.Add(folder);
        }
        return true;
    }

    [GeneratedRegex(@"\A[a-z0-9-]+@[1-9][0-9]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex Starter();

    [GeneratedRegex(@"\A(?:(?:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|\z)|(?:__pycache__|\.godot|export_credentials\.cfg)\z)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Reserved();
}
