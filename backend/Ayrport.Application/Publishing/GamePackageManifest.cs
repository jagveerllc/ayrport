using System.Text.Json;

namespace Ayrport.Application.Publishing;

/// <summary>Only declarations reconstructed from the release inventory are trusted at commit.</summary>
public sealed record PackageDeclarations(ArtifactProfile? Artifact)
{
    public static PackageDeclarations Unverified { get; } = new(Artifact: null);

    public IEnumerable<GameletDeclaration> Samples =>
        Artifact?.Previews.Select(preview => new GameletDeclaration(preview.Slug, preview.Title,
            preview.Objective ?? "", preview.DurationSeconds, null, RouteId: preview.RouteId, Mode: preview.Mode,
            Shared: preview.Shared)) ?? [];

    public void RequireCompatible(string kind)
    {
        if (kind != PublicationKinds.Game || Artifact is null)
            throw new PackageRejectedException(PackageRejections.InvalidManifest,
                "Only verified multimedia packages can be released.");
    }
}

/// <summary>Both ZIP intake and independent output verification use this contract.</summary>
public static class GamePackageManifest
{
    public const string FileName = "ayrport-game.json";
    public const string EntryPoint = "index.html";
    public const int ArtifactSchemaVersion = 3;

    // Operators can pin the same protocol on the API, worker and standalone processor.
    public static bool Compatible(string? expected) =>
        expected == null || expected == ArtifactSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);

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
            throw Invalid("Add a schema 3 ayrport-game.json at the package root.");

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

    // The size limit applies to the original UTF-8 bytes. The database representation may
    // escape non-ASCII text, making an otherwise valid profile larger after serialization.
    public static PackageDeclarations ValidateStored(ArtifactProfile profile, IReadOnlyCollection<ProcessedFile> files)
    {
        if (!files.Any(f => f.Path == FileName && f.Bytes is > 0 and <= GamePackageInspector.MaxManifestBytes) ||
            !files.Any(f => f.Path == EntryPoint))
            throw Invalid("The release is missing its manifest or entry point.");
        foreach (var file in files) CheckEntrySize(file.Path, file.Bytes);
        ArtifactInventory.Validate(profile, files.Select(f => f.Path).ToArray());
        return new(profile);
    }

    internal static void CheckEntrySize(string path, long bytes)
    {
        if (bytes <= 0 && (path == EntryPoint || path.Split('/') is ["previews", _, EntryPoint]))
            throw Invalid("Each index.html entry point must be nonempty.");
    }

    private static PackageDeclarations ParseObject(JsonElement root, IReadOnlyCollection<string> files)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number ||
            !schema.TryGetInt32(out var version))
            throw Invalid("A package needs a numeric schemaVersion.");
        if (version != ArtifactSchemaVersion)
            throw Invalid("A multimedia package requires schemaVersion 3.");
        var profile = ArtifactProfile.Parse(root);
        ArtifactInventory.Validate(profile, files);
        return new(profile);
    }

    private static PackageRejectedException Invalid(string message) =>
        new(PackageRejections.InvalidManifest, message);
}
