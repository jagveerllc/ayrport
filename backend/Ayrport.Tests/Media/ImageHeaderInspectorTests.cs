using System.Text;
using Ayrport.Application.Media;
using Ayrport.Domain.Media;

namespace Ayrport.Tests.Media;

/// <summary>The managed header check: formats, structure, polyglots, animation and every dimension limit.</summary>
public sealed class ImageHeaderInspectorTests
{
    [Theory]
    [InlineData("png")]
    [InlineData("jpeg")]
    [InlineData("webp")]
    public void Reads_the_format_and_size_of_each_accepted_type(string type)
    {
        var (bytes, format) = type switch
        {
            "png" => (TestImages.Png(640, 360), ImageFormat.Png),
            "jpeg" => (TestImages.Jpeg(640, 360), ImageFormat.Jpeg),
            _ => (TestImages.Webp(640, 360), ImageFormat.Webp)
        };

        var header = ImageHeaderInspector.Inspect(bytes, MediaProfile.Gallery);

        Assert.Equal(new ImageHeader(format, 640, 360, bytes.Length), header);
    }

    [Fact]
    public void Reads_a_lossless_and_an_extended_webp()
    {
        using var bitmap = new SkiaSharp.SKBitmap(400, 300);
        bitmap.Erase(SkiaSharp.SKColors.Teal);
        using var pixels = bitmap.PeekPixels()!;
        var lossless = pixels.Encode(new SkiaSharp.SKWebpEncoderOptions(
            SkiaSharp.SKWebpEncoderCompression.Lossless, 100))!.ToArray();
        Assert.Equal(["VP8L"], TestImages.WebpChunks(lossless));
        Assert.Equal(new ImageHeader(ImageFormat.Webp, 400, 300, lossless.Length),
            ImageHeaderInspector.Inspect(lossless, MediaProfile.Gallery));

        var simple = TestImages.Webp(400, 300);
        var extended = TestImages.ExtendedWebp(simple, 400, 300, 0x08,
            TestImages.Chunk("EXIF", Encoding.ASCII.GetBytes("MM camera notes")));
        Assert.Equal(new ImageHeader(ImageFormat.Webp, 400, 300, extended.Length),
            ImageHeaderInspector.Inspect(extended, MediaProfile.Gallery));
    }

    public static TheoryData<string, byte[]> Unsupported() => new()
    {
        { "svg", Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"400\" height=\"400\"><script>alert(1)</script></svg>") },
        { "xml svg", Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\"/>") },
        { "gif", [.. "GIF89a"u8.ToArray(), 0x90, 0x01, 0x90, 0x01, 0, 0, 0, 0x3B] },
        { "html", Encoding.UTF8.GetBytes("<!doctype html><html><body><script>alert(1)</script></body></html>") },
        { "bmp", [.. "BM"u8.ToArray(), .. new byte[60]] },
        { "tiff", [0x49, 0x49, 0x2A, 0x00, .. new byte[60]] },
        { "avif", [0, 0, 0, 0x1C, .. "ftypavif"u8.ToArray(), .. new byte[40]] },
        { "zip", [.. "PK\u0003\u0004"u8.ToArray(), .. new byte[60]] },
        { "empty", [] }
    };

    [Theory]
    [MemberData(nameof(Unsupported))]
    public void Refuses_anything_but_png_jpeg_and_webp(string name, byte[] bytes)
    {
        var error = Assert.Throws<MediaRejectedException>(() =>
            ImageHeaderInspector.Inspect(bytes, MediaProfile.Gallery));
        Assert.True(error.Code == MediaRejectedException.Unsupported, name);
    }

    public static TheoryData<string, byte[]> Polyglots()
    {
        var png = TestImages.Png(640, 360);
        var jpeg = TestImages.Jpeg(640, 360);
        var webp = TestImages.Webp(640, 360);
        var zip = "PK\u0003\u0004 a zip entry ... PK\u0005\u0006"u8.ToArray();
        return new()
        {
            { "png followed by a zip", [.. png, .. zip] },
            { "webp followed by bytes", [.. webp, .. zip] },
            { "png text with a script", TestImages.PngText(png, "Comment", "<script>alert(1)</script>") },
            { "png text with html", TestImages.PngText(png, "Comment", "<!DOCTYPE html><HTML>") },
            { "png chunk with a zip", TestImages.WithPngChunk(png, "zzZz", zip) },
            { "jpeg comment with svg", TestImages.WithJpegSegment(jpeg, 0xFE, "<svg onload=alert(1)>"u8.ToArray()) },
            { "jpeg app segment with pdf", TestImages.WithJpegSegment(jpeg, 0xE5, "%PDF-1.7 trailer"u8.ToArray()) },
            { "webp chunk with a zip", TestImages.ExtendedWebp(webp, 640, 360, 0, TestImages.Chunk("ZZZZ", zip)) }
        };
    }

    [Theory]
    [MemberData(nameof(Polyglots))]
    public void Refuses_polyglots_with_another_format_outside_or_inside_the_image(string name, byte[] bytes)
    {
        var error = Assert.Throws<MediaRejectedException>(() =>
            ImageHeaderInspector.Inspect(bytes, MediaProfile.Gallery));
        Assert.True(error.Code == MediaRejectedException.Invalid, $"{name}: {error.Code}");
    }

    /// <summary>
    /// Phones put a second picture (for screens that show brighter whites) or data of their own after a photo's end. The
    /// decoder gets the photo alone.
    /// </summary>
    [Fact]
    public void Reads_a_photo_only_to_its_end()
    {
        var jpeg = TestImages.Jpeg(640, 360);
        byte[] photo = [.. jpeg, .. TestImages.Jpeg(320, 180), .. "SEFH and more of a phone's own data"u8];
        Assert.Equal(new ImageHeader(ImageFormat.Jpeg, 640, 360, jpeg.Length),
            ImageHeaderInspector.Inspect(photo, MediaProfile.Gallery));
    }

    public static TheoryData<string, byte[]> Malformed()
    {
        var png = TestImages.Png(640, 360);
        var jpeg = TestImages.Jpeg(640, 360);
        var webp = TestImages.Webp(640, 360);
        return new()
        {
            { "truncated png", png[..(png.Length - 20)] },
            { "png without iend", png[..(png.Length - 12)] },
            { "truncated jpeg", jpeg[..(jpeg.Length / 2)] },
            { "jpeg without eoi", jpeg[..(jpeg.Length - 2)] },
            { "truncated webp", webp[..(webp.Length - 10)] },
            { "png signature only", png[..8] },
            { "jpeg soi only", [0xFF, 0xD8, 0xFF] }
        };
    }

    [Theory]
    [MemberData(nameof(Malformed))]
    public void Refuses_truncated_and_malformed_files(string name, byte[] bytes)
    {
        var error = Assert.Throws<MediaRejectedException>(() =>
            ImageHeaderInspector.Inspect(bytes, MediaProfile.Gallery));
        Assert.True(error.Code == MediaRejectedException.Invalid, $"{name}: {error.Code}");
    }

    [Fact]
    public void Refuses_animated_png_and_webp()
    {
        var apng = TestImages.WithPngChunk(TestImages.Png(640, 360), "acTL", new byte[8]);
        var webp = TestImages.AnimatedWebp(640, 360);

        Assert.Equal(MediaRejectedException.Invalid, Assert.Throws<MediaRejectedException>(() =>
            ImageHeaderInspector.Inspect(apng, MediaProfile.Gallery)).Code);
        var animated = Assert.Throws<MediaRejectedException>(() =>
            ImageHeaderInspector.Inspect(webp, MediaProfile.Gallery));
        Assert.Equal(MediaRejectedException.Invalid, animated.Code);
        Assert.Contains("Animated", animated.Message);
    }

    [Theory]
    [InlineData(8193, 400)]
    [InlineData(400, 8193)]
    [InlineData(6000, 6000)]
    [InlineData(100_000, 100_000)]
    public void Refuses_a_decompression_bomb_from_its_header_alone(int width, int height)
    {
        // A tiny file that claims a huge canvas: rejected before any pixel would be decoded.
        var bomb = TestImages.PngBomb(width, height);
        Assert.True(bomb.Length < 4096);

        var error = Assert.Throws<MediaRejectedException>(() =>
            ImageHeaderInspector.Inspect(bomb, MediaProfile.Gallery));

        Assert.Equal(MediaRejectedException.Dimensions, error.Code);
    }

    [Fact]
    public void Accepts_exactly_the_pixel_and_side_limits()
    {
        ImageHeaderInspector.CheckDimensions(8192, 3051, MediaProfile.Gallery);
        ImageHeaderInspector.CheckDimensions(5000, 5000, MediaProfile.Gallery);
        Assert.Throws<MediaRejectedException>(() =>
            ImageHeaderInspector.CheckDimensions(5000, 5001, MediaProfile.Gallery));
    }

    [Theory]
    [InlineData(MediaProfile.Logo, 128, 128, true)]
    [InlineData(MediaProfile.Logo, 127, 400, false)]
    [InlineData(MediaProfile.Gallery, 320, 180, true)]
    [InlineData(MediaProfile.Gallery, 180, 320, true)]
    [InlineData(MediaProfile.Gallery, 319, 300, false)]
    [InlineData(MediaProfile.Gallery, 400, 179, false)]
    public void Applies_the_minimum_size_of_each_profile(MediaProfile profile, int width, int height, bool allowed)
    {
        void Check() => ImageHeaderInspector.CheckDimensions(width, height, profile);
        if (allowed) Check();
        else Assert.Equal(MediaRejectedException.Dimensions, Assert.Throws<MediaRejectedException>(Check).Code);
    }

    [Fact]
    public void Refuses_more_than_the_byte_limit_before_reading_the_format()
    {
        var bytes = new byte[GameMediaLimits.MaxBytes + 1];

        var error = Assert.Throws<MediaRejectedException>(() =>
            ImageHeaderInspector.Inspect(bytes, MediaProfile.Gallery));

        Assert.Equal(MediaRejectedException.TooLarge, error.Code);
    }

    [Fact]
    public void Accepts_ordinary_metadata_without_another_format_in_it()
    {
        var png = TestImages.PngText(TestImages.Png(640, 360), "Software", "A <b>screenshot</b> tool");
        var jpeg = TestImages.WithExifOrientation(TestImages.Jpeg(640, 360), 1, "Taken in the study");

        Assert.Equal(ImageFormat.Png, ImageHeaderInspector.Inspect(png, MediaProfile.Gallery).Format);
        Assert.Equal(ImageFormat.Jpeg, ImageHeaderInspector.Inspect(jpeg, MediaProfile.Gallery).Format);
    }

    [Fact]
    public void Plans_fit_and_crop_renditions_without_enlarging()
    {
        var full = MediaRenditions.Gallery.Single(s => s.Name == "full");
        var thumb = MediaRenditions.Gallery.Single(s => s.Name == "thumb");
        var logo = MediaRenditions.Logo.Single();

        Assert.Equal(new RenditionPlan(0, 0, 3840, 2160, 1920, 1080), MediaRenditions.Plan(full, 3840, 2160));
        Assert.Equal(new RenditionPlan(0, 0, 400, 300, 400, 300), MediaRenditions.Plan(full, 400, 300));
        Assert.Equal(new RenditionPlan(0, 0, 1080, 1920, 1080, 1920), MediaRenditions.Plan(full, 1080, 1920));
        Assert.Equal(new RenditionPlan(0, 656, 1080, 607, 480, 270), MediaRenditions.Plan(thumb, 1080, 1920));
        Assert.Equal(new RenditionPlan(0, 0, 320, 180, 320, 180), MediaRenditions.Plan(thumb, 320, 180));
        Assert.Equal(new RenditionPlan(200, 0, 600, 600, 512, 512), MediaRenditions.Plan(logo, 1000, 600));
        Assert.Equal(new RenditionPlan(0, 0, 200, 200, 200, 200), MediaRenditions.Plan(logo, 200, 200));
    }
}
