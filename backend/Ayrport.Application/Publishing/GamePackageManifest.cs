using System.Text.Json;

namespace Ayrport.Application.Publishing;

/// <summary>Plain web builds are compatible with both kinds. Explicit declarations bind the build to one kind.</summary>
public sealed record PackageDeclarations(string? RequiredKind, IReadOnlyList<GameletDeclaration> Gamelets,
    StoryDeclaration? Story, ArtifactProfile? Artifact = null)
{
    public static PackageDeclarations Web { get; } = new(null, [], null);

    public IEnumerable<GameletDeclaration> Samples =>
        Artifact?.Previews.Select(preview => new GameletDeclaration(preview.Slug, preview.Title,
            preview.Objective ?? "", preview.DurationSeconds, null, RouteId: preview.RouteId, Mode: preview.Mode))
        ?? Story?.Excerpts.Select(excerpt => excerpt.AsDeclaration())
        ?? Gamelets;

    public void RequireCompatible(string kind)
    {
        if (kind is not (PublicationKinds.Game or PublicationKinds.Story) ||
            RequiredKind is not null && RequiredKind != kind)
            throw new PackageRejectedException(PackageRejections.InvalidManifest,
                "The package's declarations do not match this publication kind.");
    }
}

/// <summary>
/// The package contract, checked both before extraction (<see cref="GamePackageInspector"/>) and by trusted output
/// verification (<see cref="ProcessedOutputVerifier"/>). A package needs <c>index.html</c> at its root; a
/// <c>ayrport-game.json</c> there is optional, and without one the package is a plain web build.
/// </summary>
public static class GamePackageManifest
{
    public const string FileName = "ayrport-game.json";
    public const string EntryPoint = "index.html";
    public const int ArtifactSchemaVersion = 3;

    /// <summary>
    /// Checks a package's files, and its manifest when it has one (<paramref name="manifest"/> null: none). Both trust
    /// boundaries use it, for gamelets, story routes and excerpts too.
    /// </summary>
    /// <exception cref="PackageRejectedException">The package doesn't meet the contract.</exception>
    public static PackageDeclarations Parse(Stream? manifest, IReadOnlyCollection<string> files)
    {
        var names = files.ToHashSet(StringComparer.Ordinal);
        if (!names.Contains(EntryPoint))
            throw names.Any(name => name.EndsWith("/" + EntryPoint, StringComparison.OrdinalIgnoreCase))
                ? new PackageRejectedException(PackageRejections.IndexInSubfolder,
                    "index.html is in a subfolder, not at the package root.")
                : new PackageRejectedException(PackageRejections.MissingIndex,
                    "The package has no index.html at its root.");
        if (manifest is null)
        {
            if (names.Contains(FileName))
                throw new ArgumentException("The package lists a manifest that wasn't given.", nameof(manifest));
            return PackageDeclarations.Web;
        }

        try
        {
            var buffer = new byte[GamePackageInspector.MaxManifestBytes + 1];
            var count = manifest.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (count == buffer.Length) throw Invalid("The manifest is larger than 32 KiB.");
            var start = buffer.AsSpan(0, count).StartsWith(System.Text.Encoding.UTF8.Preamble) ? 3 : 0;
            using var document = JsonDocument.Parse(buffer.AsMemory(start, count - start), new JsonDocumentOptions { MaxDepth = 8 });
            return ParseObject(document.RootElement, files);
        }
        catch (JsonException error)
        {
            throw new PackageRejectedException(PackageRejections.InvalidManifest,
                "The game manifest is not valid JSON: " + error.Message);
        }
        catch (InvalidOperationException)
        {
            // System.Text.Json decodes escaped surrogates lazily when a property name or value is read.
            throw Invalid("The manifest contains invalid text.");
        }
    }

    private static PackageDeclarations ParseObject(JsonElement root, IReadOnlyCollection<string> files)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number ||
            !schema.TryGetInt32(out var version))
            throw Invalid("A package needs a numeric schemaVersion.");
        if (version == ArtifactSchemaVersion)
        {
            var profile = ArtifactProfile.Parse(root);
            ArtifactInventory.Validate(profile, files);
            return new(PublicationKinds.Game, [], null, profile);
        }

        if (version != 2 || !root.TryGetProperty("entrypoint", out var entry) || entry.ValueKind != JsonValueKind.String ||
            entry.GetString() != EntryPoint)
            throw Invalid("The manifest must declare a supported schemaVersion and the entrypoint index.html.");

        // Ambiguous duplicate properties must not be interpreted differently by different consumers.
        var properties = new HashSet<string>(StringComparer.Ordinal);
        if (root.EnumerateObject().Any(property => !properties.Add(property.Name)))
            throw Invalid("The manifest contains duplicate properties.");

        if (!root.TryGetProperty("runtime", out var runtime) || runtime.ValueKind != JsonValueKind.String ||
            runtime.GetString() != "web")
            throw Invalid("The manifest must declare the web runtime.");
        if (root.TryGetProperty("engine", out var engine) &&
            (engine.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(engine.GetString())))
            throw Invalid("Optional engine metadata must be a non-empty string.");
        if (properties.Contains("excerpts"))
            throw Invalid("Excerpts belong in the story extension.");
        if (root.TryGetProperty("story", out var story))
        {
            if (properties.Contains("gamelets")) throw Invalid("A story can't have gamelets.");
            return new(PublicationKinds.Story, [], StoryDeclaration.Parse(story));
        }
        return root.TryGetProperty("gamelets", out var gamelets)
            ? new(PublicationKinds.Game, GameletDeclaration.Parse(gamelets), null)
            : PackageDeclarations.Web;
    }

    private static PackageRejectedException Invalid(string message) =>
        new(PackageRejections.InvalidManifest, message);
}
