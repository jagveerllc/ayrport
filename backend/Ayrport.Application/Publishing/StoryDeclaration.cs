using Jagveer.Platform.Contracts.Formats;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Application.Common;

namespace Ayrport.Application.Publishing;

/// <summary>Public, release-scoped destinations. The reader's scene graph is private to the package.</summary>
public sealed record StoryDeclaration(int Version, IReadOnlyList<string> Routes, IReadOnlyList<ExcerptDeclaration> Excerpts)
{
    public const int MaxRoutes = 256;
    public const int MaxExcerpts = 20;

    public string Write() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    /// <summary>Restore a verified release declaration, if the author supplied one.</summary>
    public static StoryDeclaration? Read(string? json)
    {
        if (json is null) return null;
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
        return Parse(document.RootElement);
    }

    internal static StoryDeclaration Parse(JsonElement story)
    {
        RequireKnownFields(story, "version", "routes", "excerpts");
        if (!story.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var number) || number != 1)
            throw Invalid("The story extension requires version 1.");

        if (!story.TryGetProperty("routes", out var routes) || routes.ValueKind != JsonValueKind.Array ||
            routes.GetArrayLength() is < 1 or > MaxRoutes)
            throw Invalid("story.routes must list between 1 and 256 named destinations.");
        var ordered = new List<string>();
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var route in routes.EnumerateArray())
        {
            var id = route.ValueKind == JsonValueKind.String ? route.GetString() : null;
            if (!GameletDeclaration.IsSlug(id) || !targets.Add(id))
                throw Invalid("Each story route must be a unique slug.");
            ordered.Add(id);
        }

        var excerpts = new List<ExcerptDeclaration>();
        if (!story.TryGetProperty("excerpts", out var samples)) return new(1, ordered, excerpts);
        if (samples.ValueKind != JsonValueKind.Array || samples.GetArrayLength() > MaxExcerpts)
            throw Invalid("story.excerpts must list at most 20 excerpts.");

        var slugs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sample in samples.EnumerateArray())
        {
            RequireKnownFields(sample, "slug", "title", "routeId", "durationSeconds", "suitability", "contentNotes");
            var slug = Text(sample, "slug");
            var route = Text(sample, "routeId");
            if (!GameletDeclaration.IsSlug(slug) || !slugs.Add(slug))
                throw Invalid("Each story excerpt requires a unique slug.");
            if (route is null || !targets.Contains(route))
                throw Invalid("An excerpt's routeId must name a destination in this story.");
            if (ShownText.Clean(Text(sample, "title"), 80) is not { } title ||
                !sample.TryGetProperty("durationSeconds", out var duration) || duration.ValueKind != JsonValueKind.Number ||
                !duration.TryGetInt32(out var seconds) || seconds is < 1 or > 120)
                throw Invalid("An excerpt needs a title and an integer durationSeconds from 1 to 120.");

            var rating = sample.TryGetProperty("suitability", out _) ? Text(sample, "suitability") : "general";
            var notes = ShownText.Clean(Text(sample, "contentNotes"), 500);
            if (rating is not ("general" or "mature") ||
                notes is null && (rating == "mature" || sample.TryGetProperty("contentNotes", out _)))
                throw Invalid("An excerpt needs general or mature suitability, with content notes for mature themes.");
            excerpts.Add(new(slug, title, seconds, route, rating, notes));
        }
        return new(1, ordered, excerpts);
    }

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void RequireKnownFields(JsonElement item, params ReadOnlySpan<string> allowed)
    {
        if (item.ValueKind != JsonValueKind.Object) throw Invalid("Expected a story or excerpt object.");
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in item.EnumerateObject())
            if (!allowed.Contains(property.Name) || !fields.Add(property.Name))
                throw Invalid("A story or excerpt has an unknown or duplicate property.");
    }

    private static PackageRejectedException Invalid(string message) =>
        new(PackageRejections.InvalidManifest, message);
}

public sealed record ExcerptDeclaration(string Slug, string Title, int DurationSeconds, string RouteId,
    string Suitability = "general",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ContentNotes = null)
{
    // Store in the same twenty slots as project challenges, without objectives or achievements.
    public GameletDeclaration AsDeclaration() => new(Slug, Title, "", DurationSeconds, null, RouteId, Suitability, ContentNotes);
}
