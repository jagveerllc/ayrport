using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Application.Media;
using Ayrport.Domain.Media;
using SkiaSharp;

namespace Ayrport.Processor;

/// <summary>
/// Turns one untrusted upload into verified renditions. Run only in the isolated processor: it is the
/// one place native image codecs see uploaded bytes. The header is checked before the codec runs, the codec's own
/// reading of it must agree, and the output is re-encoded from decoded sRGB pixels with no metadata at all.
/// </summary>
public static class MediaProcessor
{
    private static readonly SKSamplingOptions Halving = new(SKFilterMode.Linear, SKMipmapMode.None);
    private static readonly SKSamplingOptions Final = new(SKCubicResampler.Mitchell);

    /// <summary>
    /// Writes <paramref name="outputDirectory"/> (which must not exist): the renditions and their inventory, or
    /// a rejection alone when the image is refused. Throws only for I/O and other processing failures.
    /// </summary>
    public static async Task<ProcessedMedia> ProcessAsync(string sourcePath, string outputDirectory,
        MediaProfile profile, CancellationToken ct = default)
    {
        if (Directory.Exists(outputDirectory) || File.Exists(outputDirectory))
            throw new IOException("The output directory already exists.");
        Directory.CreateDirectory(outputDirectory);
        try
        {
            try
            {
                if (new FileInfo(sourcePath).Length > WorkMediaLimits.MaxBytes)
                    throw new MediaRejectedException(MediaRejectedException.TooLarge, "The image is too large.");
                var source = await File.ReadAllBytesAsync(sourcePath, ct);
                var inventory = Render(source, profile, outputDirectory, ct);
                await WriteJsonAsync(Path.Combine(outputDirectory, ProcessedMediaVerifier.InventoryFile), inventory, ct);
                return new(inventory, null);
            }
            catch (MediaRejectedException rejected)
            {
                foreach (var partial in Directory.EnumerateFiles(outputDirectory))
                    File.Delete(partial);
                await WriteJsonAsync(Path.Combine(outputDirectory, ProcessedMediaVerifier.RejectionFile),
                    new MediaRejection(rejected.Code), ct);
                return new(null, rejected.Code);
            }
        }
        catch
        {
            Directory.Delete(outputDirectory, recursive: true);
            throw;
        }
    }

    private static MediaInventory Render(byte[] source, MediaProfile profile, string outputDirectory,
        CancellationToken ct)
    {
        if (profile == MediaProfile.Svg) return RenderSvg(VectorGraphic.Read(source), outputDirectory, ct);
        // Bombs, animation, polyglots and the dimension limits are refused here, before any pixel is decoded.
        var header = ImageHeaderInspector.Inspect(source, profile);
        using var data = SKData.CreateCopy(source.AsSpan(0, header.Length));
        using var codec = SKCodec.Create(data) ?? throw Invalid("The image couldn't be read.");
        var format = header.Format switch
        {
            ImageFormat.Png => SKEncodedImageFormat.Png,
            ImageFormat.Jpeg => SKEncodedImageFormat.Jpeg,
            _ => SKEncodedImageFormat.Webp
        };
        if (codec.EncodedFormat != format || codec.Info.Width != header.Width ||
            codec.Info.Height != header.Height || codec.FrameCount > 1)
            throw Invalid("The image doesn't match its header.");

        // Decode into sRGB: an embedded colour profile is applied here and never carried forward.
        var decodeInfo = new SKImageInfo(header.Width, header.Height, SKColorType.Rgba8888, SKAlphaType.Premul,
            SKColorSpace.CreateSrgb());
        using var decoded = new SKBitmap(decodeInfo);
        if (codec.GetPixels(decodeInfo, decoded.GetPixels()) != SKCodecResult.Success)
            throw Invalid("The image is damaged or truncated.");
        ct.ThrowIfCancellationRequested();

        using var rotated = Orient(decoded, codec.EncodedOrigin);
        var oriented = rotated ?? decoded;
        var quality = profile == MediaProfile.Logo ? 90 : 82;
        var renditions = new List<MediaInventoryRendition>();
        foreach (var spec in MediaRenditions.For(profile))
        {
            ct.ThrowIfCancellationRequested();
            var plan = MediaRenditions.Plan(spec, oriented.Width, oriented.Height);
            using var cropped = new SKBitmap();
            if (!oriented.ExtractSubset(cropped,
                    SKRectI.Create(plan.CropX, plan.CropY, plan.CropWidth, plan.CropHeight)))
                throw new IOException("The rendition couldn't be cropped.");
            using var scaled = Scale(cropped, plan.Width, plan.Height);
            renditions.Add(WriteRendition(outputDirectory, spec.Name, plan, Encode(scaled, quality)));
        }
        return new(header.Format.ToString().ToLowerInvariant(), oriented.Width, oriented.Height, renditions);
    }

    private static MediaInventory RenderSvg(VectorGraphic graphic, string outputDirectory, CancellationToken ct)
    {
        using var svg = new Svg.Skia.SKSvg();
        var picture = svg.FromSvg(graphic.Poster()) ?? throw Invalid("The SVG poster could not be drawn.");
        var bounds = picture.CullRect;
        if (bounds.Width <= 0 || bounds.Height <= 0) throw Invalid("The SVG drawing has no area.");
        var header = graphic.Header;
        var renditions = new List<MediaInventoryRendition>();
        foreach (var spec in MediaRenditions.For(MediaProfile.Svg))
        {
            ct.ThrowIfCancellationRequested();
            var plan = MediaRenditions.VectorPlan(spec, header.Width, header.Height);
            if (spec.Name == "full")
            {
                renditions.Add(WriteRendition(outputDirectory, spec.Name, plan, graphic.Canonical, svg: true));
                continue;
            }
            using var poster = new SKBitmap(plan.Width, plan.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(poster);
            canvas.Clear(SKColors.Transparent);
            var sx = plan.Width / bounds.Width;
            var sy = plan.Height / bounds.Height;
            var scale = spec.Crop ? Math.Max(sx, sy) : Math.Min(sx, sy);
            canvas.Translate(plan.Width / 2f, plan.Height / 2f);
            canvas.Scale(scale);
            canvas.Translate(-bounds.MidX, -bounds.MidY);
            canvas.DrawPicture(picture);
            renditions.Add(WriteRendition(outputDirectory, spec.Name, plan, Encode(poster, 82)));
        }
        return new(header.Format.ToString().ToLowerInvariant(), header.Width, header.Height, renditions);
    }

    private static MediaInventoryRendition WriteRendition(string directory, string name, RenditionPlan plan,
        byte[] bytes, bool svg = false)
    {
        File.WriteAllBytes(Path.Combine(directory, ProcessedMediaVerifier.FileName(name, svg)), bytes);
        return new(name, plan.Width, plan.Height, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static byte[] Encode(SKBitmap image, int quality)
    {
        using var pixels = image.PeekPixels() ?? throw new IOException("The rendition has no pixels.");
        // Skia's WebP encoder embeds an ICC profile for any colour space; the pixels are sRGB already, so
        // encode them without one. The encoder writes no EXIF or XMP of its own.
        using var bare = new SKPixmap(pixels.Info.WithColorSpace(null), pixels.GetPixels(), pixels.RowBytes);
        using var webp = bare.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, quality))
            ?? throw new IOException("The rendition couldn't be encoded.");
        return webp.ToArray();
    }

    /// <summary>Applies the EXIF orientation, or returns null when the pixels are already upright.</summary>
    private static SKBitmap? Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft)
            return null;
        float w = source.Width, h = source.Height;
        // Each matrix maps a stored pixel (x, y) to where it is displayed.
        var matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity
        };
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or
            SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var upright = new SKBitmap(source.Info.WithSize(swap ? source.Height : source.Width,
            swap ? source.Width : source.Height));
        using var canvas = new SKCanvas(upright);
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(matrix);
        canvas.DrawBitmap(source, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None));
        return upright;
    }

    /// <summary>Halves with a box filter while that stays at least the target size, then resamples once.</summary>
    private static SKBitmap Scale(SKBitmap source, int width, int height)
    {
        var current = source;
        try
        {
            while (current.Width / 2 >= width && current.Height / 2 >= height)
            {
                var half = new SKBitmap(current.Info.WithSize(current.Width / 2, current.Height / 2));
                if (!current.ScalePixels(half, Halving))
                    throw new IOException("The rendition couldn't be scaled.");
                if (!ReferenceEquals(current, source)) current.Dispose();
                current = half;
            }
            var result = new SKBitmap(current.Info.WithSize(width, height));
            if (!current.ScalePixels(result, Final))
                throw new IOException("The rendition couldn't be scaled.");
            return result;
        }
        finally
        {
            if (!ReferenceEquals(current, source)) current.Dispose();
        }
    }

    private static async Task WriteJsonAsync<T>(string path, T value, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(file, value, ProcessedMediaVerifier.Json, ct);
    }

    private static MediaRejectedException Invalid(string message) => new(MediaRejectedException.Invalid, message);
}
