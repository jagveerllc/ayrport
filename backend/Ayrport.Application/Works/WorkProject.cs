using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Application.Works;

public sealed record ProjectOptions(bool Enabled);

/// <summary>What makes the work of a source part whose files don't play as they are.</summary>
/// <param name="Recipe">How, as the builders know it.</param>
/// <param name="Made">The files of the work that the last build made.</param>
public sealed record WorkBuild(string Recipe, IReadOnlySet<string> Made);

/// <summary>
/// What somebody writes in Studio: an <c>.ayr</c> file, unpacked. Its <c>ayr.json</c>, the files of the work and its source part have
/// the names that they have in the file, so a version is this project, packed. While it is written it may be incomplete. Each file
/// that isn't text is named by its SHA-256 and belongs to the title.
/// </summary>
public static class WorkProject
{
    /// <summary>What the work says about itself (LIST-1).</summary>
    public const string Contents = "ayr.json";

    /// <summary>Where a file keeps what it was made from (SRC-1).</summary>
    public const string Source = "source/";
    public const string SourceList = Source + "source.json";

    public static bool Valid(JsonElement project) => TryRead(project, out _);

    public static bool MatchesFiles(JsonElement project, IReadOnlyList<string>? files) =>
        TryRead(project, out var references) && references.Count == (files?.Count ?? 0) && references.SetEquals(files ?? []);

    /// <summary>The files of a valid project.</summary>
    public static IEnumerable<(string Path, JsonElement File)> Files(JsonElement project) =>
        project.GetProperty("files").EnumerateArray().Select(file => (file.GetProperty("path").GetString()!, file));

    /// <summary>The text of a file, or null when the project has none of this name.</summary>
    public static string? Text(JsonElement project, string path) =>
        Files(project).Where(file => file.Path == path).Select(file => ProjectJson.Text(file.File, "text")).FirstOrDefault();

    /// <summary>It says what it is, and there is something of it besides that.</summary>
    public static bool Ready(JsonElement project) => Valid(project) && !string.IsNullOrWhiteSpace(Text(project, Contents)) &&
        Files(project).Any(file => file.Path != Contents && !file.Path.StartsWith(Source, StringComparison.Ordinal));

    /// <summary>
    /// What has to build the work, by the <c>kind</c> of its source part. Null when that has none, is wrong or says that its files
    /// are what plays. What the last build made is in a member of ours (VER-9), which Studio writes.
    /// </summary>
    public static WorkBuild? Build(JsonElement project)
    {
        if (!Valid(project) || Text(project, SourceList) is not { } text) return null;
        try
        {
            using var list = JsonDocument.Parse(text);
            var recipe = ProjectJson.Text(list.RootElement, "kind") switch
            {
                "godot" => "godot-v1", "ayrport.org:vite" => "web-v1", _ => null
            };
            if (recipe is null) return null;
            var made = list.RootElement.TryGetProperty("ayrport.org:build", out var build) && build.ValueKind == JsonValueKind.Object &&
                build.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array
                ? files.EnumerateArray().Where(file => file.ValueKind == JsonValueKind.String).Select(file => file.GetString()!) : [];
            return new(recipe, made.ToHashSet(StringComparer.Ordinal));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }
    }

    private static bool TryRead(JsonElement project, out HashSet<string> references)
    {
        references = new(StringComparer.Ordinal);
        try
        {
            if (!ProjectJson.Fields(project, "files")) return false;
            var files = project.GetProperty("files");
            if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() > WorkDrafts.MaxFiles) return false;
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files.EnumerateArray())
            {
                if (ProjectJson.Text(file, "path") is not { Length: > 0 and <= PackagePath.MaxLength } path ||
                    !AddPath(path, paths, folders)) return false;
                if (ProjectJson.Text(file, "sha256") is { } hash)
                {
                    if (!ProjectJson.Fields(file, "path", "sha256") || !WorkDrafts.IsSha256(hash)) return false;
                    references.Add(hash);
                }
                else if (!ProjectJson.Fields(file, "path", "text") || ProjectJson.Text(file, "text") is not { } text ||
                    text.Contains('\0')) return false;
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
        if (!paths.Add(path) || folders.Contains(path) || PackagePath.Refusal(path) is not null) return false;
        for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
        {
            if (paths.Contains(path[..slash])) return false;
            folders.Add(path[..slash]);
        }
        return true;
    }
}
