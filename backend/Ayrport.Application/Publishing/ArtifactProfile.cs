using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Ayrport.Application.Publishing;

/// <param name="Shared">Files of the release, outside its own folder, that the preview may load at their usual paths.</param>
public sealed record ArtifactPreview(string Slug, string Mode, string Title, int DurationSeconds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Objective = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RouteId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Shared = null)
{
    public const int MaxShared = 100;
}

/// <summary>Release metadata. Requested capabilities are hints and never grant permissions.</summary>
public sealed partial record ArtifactProfile(string Action, IReadOnlyList<string> Categories,
    IReadOnlyList<string> Capabilities, IReadOnlyList<string> Routes, IReadOnlyList<ArtifactPreview> Previews)
{
    public string ToJson() => JsonSerializer.Serialize(new
    {
        schemaVersion = 3, runtime = "web", entrypoint = "index.html",
        Action, Categories, Capabilities, Routes, Previews
    }, JsonSerializerOptions.Web);

    /// <summary>Read the persisted profile of an activated release. A declaration is optional.</summary>
    public static ArtifactProfile? Read(string? json)
    {
        if (json is null) return null;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            return Parse(document.RootElement);
        }
        catch (JsonException)
        {
            throw Invalid("Invalid release JSON.");
        }
    }

    public static ArtifactProfile Parse(JsonElement root)
    {
        try
        {
            RequireFields(root, "schemaVersion", "runtime", "entrypoint", "action", "categories",
                "capabilities", "routes", "previews");
            if (Integer(root, "schemaVersion") != 3 || Text(root, "runtime") != "web" ||
                Text(root, "entrypoint") != "index.html")
                throw Invalid("Expected a version 3 web release with entrypoint index.html.");

            var action = Text(root, "action") ?? "explore";
            if (action is not ("explore" or "play" or "read" or "watch" or "listen" or "view"))
                throw Invalid("Unknown release action.");

            var categories = Slugs(root, "categories", 12);
            var capabilities = Slugs(root, "capabilities", 5);
            if (capabilities.Any(c => c is not ("progress" or "preferences" or "scores" or "achievements" or "rooms")))
                throw Invalid("Unknown capability.");
            var routes = Slugs(root, "routes", 256);
            return new(action, categories, capabilities, routes, ParsePreviews(root, routes));
        }
        catch (InvalidOperationException)
        {
            // JsonElement decodes property names and strings lazily, including escaped surrogate pairs.
            throw Invalid("Invalid Unicode in the release declaration.");
        }
    }

    private static IReadOnlyList<ArtifactPreview> ParsePreviews(JsonElement root, IReadOnlyList<string> routes)
    {
        if (!root.TryGetProperty("previews", out var values)) return [];
        if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() > 20)
            throw Invalid("previews must be an array with at most 20 entries.");
        var previews = new List<ArtifactPreview>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in values.EnumerateArray())
        {
            RequireFields(item, "slug", "mode", "title", "durationSeconds", "objective", "routeId",
                "shared");
            var slug = Text(item, "slug");
            if (slug is null || !IsSlug(slug) || !seen.Add(slug))
                throw Invalid("Each preview needs a unique slug.");
            var mode = Text(item, "mode");
            if (mode is not ("view" or "clip" or "continue" or "challenge"))
                throw Invalid("Unknown preview mode.");
            var seconds = Integer(item, "durationSeconds");
            if (seconds is < 1 or > 120 || mode == "challenge" && seconds < 5)
                throw Invalid("Invalid preview duration.");
            var title = Text(item, "title");
            if (title is null || !IsLabel(title, 80))
                throw Invalid("Invalid preview title.");
            var objective = Text(item, "objective");
            if (mode == "challenge" ? objective is null || !IsLabel(objective, 200) : objective is not null)
                throw Invalid("Only challenge previews require an objective.");
            var route = Text(item, "routeId");
            if (mode == "continue" ? route is null || !routes.Contains(route) : route is not null)
                throw Invalid("Only continuation previews require a declared route.");
            previews.Add(new(slug, mode, title, seconds, objective, route, SharedFiles(item)));
        }
        return previews.AsReadOnly();
    }

    // Exact paths only. ArtifactInventory checks that the release has each of them.
    private static IReadOnlyList<string>? SharedFiles(JsonElement preview)
    {
        if (!preview.TryGetProperty("shared", out var values)) return null;
        if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() is < 1 or > ArtifactPreview.MaxShared ||
            values.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String))
            throw Invalid($"shared must list 1 to {ArtifactPreview.MaxShared} files of the release.");
        var paths = values.EnumerateArray().Select(v => v.GetString()!).ToArray();
        if (paths.Distinct(StringComparer.Ordinal).Count() != paths.Length || paths.Any(path =>
                path is "" or WorkPackageManifest.EntryPoint or WorkPackageManifest.FileName ||
                path.StartsWith("previews/", StringComparison.Ordinal)))
            throw Invalid("shared must name each file once, and neither a page of a preview nor the manifest.");
        return paths.AsReadOnly();
    }

    private static IReadOnlyList<string> Slugs(JsonElement root, string name, int limit)
    {
        if (!root.TryGetProperty(name, out var array)) return [];
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > limit)
            throw Invalid($"{name} must be an array with at most {limit} entries.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<string>();
        foreach (var value in array.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } slug ||
                !IsSlug(slug) || !seen.Add(slug))
                throw Invalid($"{name} must contain unique slugs.");
            ordered.Add(slug);
        }
        return ordered.AsReadOnly();
    }

    [GeneratedRegex(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z", RegexOptions.NonBacktracking)]
    private static partial Regex SlugPattern();

    internal static bool IsSlug(string value) => value.Length <= 64 && SlugPattern().IsMatch(value);

    private static bool IsLabel(string value, int limit) =>
        !string.IsNullOrWhiteSpace(value) && !value.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029') &&
        value.EnumerateRunes().Count() <= limit;

    private static void RequireFields(JsonElement item, params ReadOnlySpan<string> allowed)
    {
        if (item.ValueKind != JsonValueKind.Object) throw Invalid("Expected a JSON object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in item.EnumerateObject())
            if (!allowed.Contains(property.Name) || !seen.Add(property.Name))
                throw Invalid("Unknown or duplicate property.");
    }

    private static string? Text(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String) throw Invalid($"{name} must be a string.");
        return value.GetString();
    }

    private static int Integer(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number) ? number : throw Invalid($"{name} must be an integer.");

    private static PackageRejectedException Invalid(string message) => new(PackageRejections.InvalidManifest, message);
}
