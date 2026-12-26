using Ayrport.Domain.Media;

namespace Ayrport.Application.Media;

/// <summary>The game media limits (docs/media.md). Constants, not configuration: the API, the processor and the
/// trusted verifier all hold the same values.</summary>
public static class GameMediaLimits
{
    /// <summary>The largest accepted upload.</summary>
    public const long MaxBytes = 16L * 1024 * 1024;
    public const int MaxSvgBytes = 512 * 1024;

    /// <summary>The longest side an input may declare.</summary>
    public const int MaxSide = 8192;

    /// <summary>The most pixels an input may declare (about 100 MB once decoded to RGBA).</summary>
    public const long MaxPixels = 25_000_000;

    public const int MinLogoSide = 128;
    public const int MinGalleryLongSide = 320;
    public const int MinGalleryShortSide = 180;

    /// <summary>Gallery images per game, counting those still processing.</summary>
    public const int MaxGalleryImages = 8;

    // Keep one full replacement set available while a previous edition still refers to its images.
    public static int MaxUploads(string? kind) =>
        kind == Publishing.PublicationKinds.Image ? 2 * MaxGalleryImages : MaxGalleryImages;

    public const int MaxAltText = 250;
    public const int MaxCaption = 200;

    /// <summary>The largest rendition the trusted verifier accepts from the processor.</summary>
    public const long MaxRenditionBytes = 4L * 1024 * 1024;
}

/// <summary>One output size: fit inside a box, or crop to the box's aspect first.</summary>
public sealed record RenditionSpec(string Name, int BoxWidth, int BoxHeight, bool Crop);

/// <summary>Where a rendition is cut from the oriented source, and the size it is drawn at.</summary>
public readonly record struct RenditionPlan(int CropX, int CropY, int CropWidth, int CropHeight, int Width, int Height);

/// <summary>The renditions and the arithmetic that sizes them, shared by the processor and the verifier.</summary>
public static class MediaRenditions
{
    public static readonly IReadOnlyList<RenditionSpec> Logo = [new("full", 512, 512, Crop: true)];

    public static readonly IReadOnlyList<RenditionSpec> Gallery =
    [
        new("full", 1920, 1920, Crop: false),
        new("preview", 960, 960, Crop: false),
        new("thumb", 480, 270, Crop: true)
    ];

    public static IReadOnlyList<RenditionSpec> For(MediaProfile profile) =>
        profile == MediaProfile.Logo ? Logo : Gallery;

    public static RenditionPlan VectorPlan(RenditionSpec spec, int width, int height)
    {
        // A vector has no intrinsic pixel limit. Keep the full document in its author's coordinate
        // system and rasterize only at the target sizes, including when the viewBox is tiny.
        if (spec.Name == "full") return new(0, 0, width, height, width, height);
        if (spec.Crop) return new(0, 0, width, height, spec.BoxWidth, spec.BoxHeight);
        var scale = Math.Min((double)spec.BoxWidth / width, (double)spec.BoxHeight / height);
        return new(0, 0, width, height, Math.Max(1, (int)Math.Round(width * scale)),
            Math.Max(1, (int)Math.Round(height * scale)));
    }

    public static bool IsName(string? name) => name is "full" or "preview" or "thumb";

    /// <summary>
    /// Sizes <paramref name="spec"/> for a <paramref name="width"/> × <paramref name="height"/> source: a centred crop
    /// to the box's aspect when it crops, then a scale that fits the box and never enlarges.
    /// </summary>
    public static RenditionPlan Plan(RenditionSpec spec, int width, int height)
    {
        if (width < 1 || height < 1)
            throw new ArgumentOutOfRangeException(nameof(width), "A source needs at least one pixel each way.");
        int cropWidth = width, cropHeight = height;
        if (spec.Crop)
        {
            // Compare width/height with the box's aspect without floating point: w * bh vs h * bw.
            if ((long)width * spec.BoxHeight > (long)height * spec.BoxWidth)
                cropWidth = Math.Max(1, (int)((long)height * spec.BoxWidth / spec.BoxHeight));
            else
                cropHeight = Math.Max(1, (int)((long)width * spec.BoxHeight / spec.BoxWidth));
        }
        var scale = Math.Min(1.0, Math.Min((double)spec.BoxWidth / cropWidth, (double)spec.BoxHeight / cropHeight));
        var outWidth = Math.Clamp((int)Math.Round(cropWidth * scale), 1, spec.BoxWidth);
        var outHeight = Math.Clamp((int)Math.Round(cropHeight * scale), 1, spec.BoxHeight);
        return new((width - cropWidth) / 2, (height - cropHeight) / 2, cropWidth, cropHeight, outWidth, outHeight);
    }
}

/// <summary>
/// An image refused for a reason the publisher can act on. <see cref="Code"/> is the stable problem code:
/// <c>image-too-large</c>, <c>unsupported-image</c>, <c>invalid-image</c> or <c>image-dimensions</c>.
/// </summary>
public sealed class MediaRejectedException(string code, string message) : Exception(message)
{
    public const string TooLarge = "image-too-large";
    public const string Unsupported = "unsupported-image";
    public const string Invalid = "invalid-image";
    public const string Dimensions = "image-dimensions";

    public string Code { get; } = code;

    public static bool IsKnownCode(string? code) => code is TooLarge or Unsupported or Invalid or Dimensions;
}
