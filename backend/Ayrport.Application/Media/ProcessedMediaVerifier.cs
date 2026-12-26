using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Domain.Media;

namespace Ayrport.Application.Media;

/// <summary>What the processor made of one upload: its oriented source size and each rendition.</summary>
public sealed record MediaInventory(string Format, int SourceWidth, int SourceHeight,
    IReadOnlyList<MediaInventoryRendition> Renditions);

public sealed record MediaInventoryRendition(string Name, int Width, int Height, long Bytes, string Sha256);

/// <summary>The processor's answer for an image it refused: one of the <see cref="MediaRejectedException"/> codes.</summary>
public sealed record MediaRejection(string Code);

/// <summary>A processor output: renditions to commit, or the reason the image was refused.</summary>
public sealed record ProcessedMedia(MediaInventory? Inventory, string? RejectionCode);

/// <summary>
/// The trusted side's check of a processor output directory. It never decodes pixels: it reads
/// the inventory, requires exactly the profile's renditions and nothing else, and checks each one's size, digest,
/// plain WebP container or constrained SVG document and dimensions against what the source size implies.
/// </summary>
public static class ProcessedMediaVerifier
{
    public const string InventoryFile = "media-inventory.json";
    public const string RejectionFile = "media-rejection.json";
    private const long MaxDescriptorBytes = 64 * 1024;

    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);

    public static string FileName(string rendition, bool svg = false) =>
        svg && rendition == "full" ? "full.svg" : rendition + ".webp";

    /// <param name="headerWidth">The width the API read from the upload's header.</param>
    /// <param name="headerHeight">The height the API read from the upload's header.</param>
    /// <exception cref="InvalidDataException">The output is malformed or doesn't match the upload.</exception>
    public static async Task<ProcessedMedia> VerifyAsync(string directory, MediaProfile profile,
        int headerWidth, int headerHeight, CancellationToken ct = default, ImageFormat? sourceFormat = null)
    {
        var entries = Directory.EnumerateFileSystemEntries(directory).ToList();
        foreach (var entry in entries)
        {
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("The media output may hold only regular files.");
        }
        var names = entries.Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);

        var rejectionPath = Path.Combine(directory, RejectionFile);
        if (names.Contains(RejectionFile))
        {
            if (names.Count != 1)
                throw new InvalidDataException("A media rejection comes alone.");
            var rejection = await ReadDescriptorAsync<MediaRejection>(rejectionPath, ct);
            // Only a known code reaches the publisher; anything else from the processor is a processing failure.
            return new(null, MediaRejectedException.IsKnownCode(rejection.Code) ? rejection.Code : "processing-failed");
        }

        var inventory = await ReadDescriptorAsync<MediaInventory>(Path.Combine(directory, InventoryFile), ct);
        bool svg = profile == MediaProfile.Svg;
        if (sourceFormat is { } expected && expected.IsSvg() != svg)
            throw new InvalidDataException("The media profile doesn't match the upload.");
        var specs = MediaRenditions.For(profile);
        var oriented = (inventory.SourceWidth, inventory.SourceHeight);
        if (oriented != (headerWidth, headerHeight) && (svg || oriented != (headerHeight, headerWidth)))
            throw new InvalidDataException("The media output doesn't match the upload's size.");
        if (inventory.Renditions is null || inventory.Renditions.Count != specs.Count ||
            inventory.Renditions.Any(r => r is null) ||
            !inventory.Renditions.Select(r => r.Name).ToHashSet(StringComparer.Ordinal)
                .SetEquals(specs.Select(s => s.Name)))
            throw new InvalidDataException("The media output has the wrong renditions.");
        var expectedFiles = specs.Select(s => FileName(s.Name, svg)).Append(InventoryFile);
        if (!names.SetEquals(expectedFiles))
            throw new InvalidDataException("The media output contains unexpected files.");

        foreach (var spec in specs)
        {
            var rendition = inventory.Renditions.Single(r => r.Name == spec.Name);
            var vector = svg && spec.Name == "full";
            var plan = svg ? MediaRenditions.VectorPlan(spec, headerWidth, headerHeight)
                : MediaRenditions.Plan(spec, inventory.SourceWidth, inventory.SourceHeight);
            if (rendition.Width != plan.Width || rendition.Height != plan.Height)
                throw new InvalidDataException($"The {spec.Name} rendition has the wrong size.");
            var path = Path.Combine(directory, FileName(spec.Name, svg));
            var length = new FileInfo(path).Length;
            if (length != rendition.Bytes || length is < 20 or > GameMediaLimits.MaxRenditionBytes ||
                vector && length > GameMediaLimits.MaxSvgBytes)
                throw new InvalidDataException($"The {spec.Name} rendition has the wrong length.");
            var bytes = await File.ReadAllBytesAsync(path, ct);
            if (rendition.Sha256 is not { Length: 64 } digest ||
                !string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), digest, StringComparison.Ordinal))
                throw new InvalidDataException($"The {spec.Name} rendition's digest changed.");
            ImageHeader header;
            try
            {
                if (vector)
                {
                    // Treat worker output as untrusted even when its digest matches the inventory it supplied.
                    var graphic = VectorGraphic.Read(bytes);
                    header = graphic.Header;
                    if (!bytes.AsSpan().SequenceEqual(graphic.Canonical) ||
                        sourceFormat.HasValue && sourceFormat != header.Format ||
                        inventory.Format != header.Format.ToString().ToLowerInvariant())
                        throw new InvalidDataException("The graphic is not a normalized SVG of the expected kind.");
                }
                else header = ImageHeaderInspector.Webp(bytes, strictOutput: true);
            }
            catch (MediaRejectedException error)
            { throw new InvalidDataException($"The {spec.Name} rendition failed inspection: {error.Message}"); }
            if (header.Width != plan.Width || header.Height != plan.Height)
                throw new InvalidDataException($"The {spec.Name} rendition's header has the wrong size.");
        }
        return new(inventory, null);
    }

    private static async Task<T> ReadDescriptorAsync<T>(string path, CancellationToken ct) where T : class
    {
        if (!File.Exists(path) || new FileInfo(path).Length > MaxDescriptorBytes)
            throw new InvalidDataException("The media output descriptor is missing or too large.");
        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<T>(stream, Json, ct)
                ?? throw new InvalidDataException("The media output descriptor is empty.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The media output descriptor is malformed.");
        }
    }
}
