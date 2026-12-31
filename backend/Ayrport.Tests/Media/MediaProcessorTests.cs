using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Media;
using Ayrport.Domain.Media;
using Ayrport.Processor;
using SkiaSharp;

namespace Ayrport.Tests.Media;

/// <summary>The isolated processor's renditions and the trusted verifier that accepts them.</summary>
public sealed class MediaProcessorTests : IDisposable
{
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "ayrport-media-test-" + Guid.NewGuid().ToString("N"));

    public MediaProcessorTests() => Directory.CreateDirectory(scratch);

    public void Dispose() => Directory.Delete(scratch, recursive: true);

    [Fact]
    public async Task A_gallery_image_becomes_plain_webp_renditions_the_verifier_accepts()
    {
        var (output, result) = await ProcessAsync(TestImages.Png(3840, 2160), MediaProfile.Gallery);

        Assert.Null(result.RejectionCode);
        Assert.Equal([("full", 1920, 1080), ("preview", 960, 540), ("thumb", 480, 270), ("tile", 480, 480)],
            result.Inventory!.Renditions.Select(r => (r.Name, r.Width, r.Height)));
        var verified = await ProcessedMediaVerifier.VerifyAsync(output, MediaProfile.Gallery, 3840, 2160);
        Assert.Equal(result.Inventory.Renditions, verified.Inventory!.Renditions);
        foreach (var rendition in result.Inventory.Renditions)
        {
            var bytes = await File.ReadAllBytesAsync(Path.Combine(output, rendition.Name + ".webp"));
            Assert.All(TestImages.WebpChunks(bytes), chunk => Assert.Contains(chunk, new[] { "VP8 ", "VP8L", "VP8X", "ALPH" }));
            using var decoded = SKBitmap.Decode(bytes);
            Assert.Equal((rendition.Width, rendition.Height), (decoded.Width, decoded.Height));
        }
    }

    [Theory]
    [InlineData("png", 1000, 600, 512, 512)]
    [InlineData("jpeg", 300, 200, 200, 200)]
    [InlineData("webp", 640, 640, 512, 512)]
    public async Task A_logo_becomes_one_centred_square(string type, int width, int height, int side, int _)
    {
        var bytes = type switch
        {
            "png" => TestImages.Png(width, height),
            "jpeg" => TestImages.Jpeg(width, height),
            _ => TestImages.Webp(width, height)
        };

        var (output, result) = await ProcessAsync(bytes, MediaProfile.Logo);

        Assert.Equal([("full", side, side)], result.Inventory!.Renditions.Select(r => (r.Name, r.Width, r.Height)));
        await ProcessedMediaVerifier.VerifyAsync(output, MediaProfile.Logo, width, height);
    }

    [Fact]
    public async Task Metadata_never_reaches_a_rendition()
    {
        const string secret = "SECRET-LOCATION-51.5007N";
        var png = TestImages.PngText(TestImages.Png(800, 450), "Comment", secret);
        var jpeg = TestImages.WithExifOrientation(TestImages.Jpeg(800, 450), 1, secret);
        jpeg = TestImages.WithJpegSegment(jpeg, 0xFE, Encoding.ASCII.GetBytes(secret));
        jpeg = TestImages.WithJpegSegment(jpeg, 0xE1, [.. "http://ns.adobe.com/xap/1.0/\0"u8.ToArray(),
            .. Encoding.ASCII.GetBytes($"<x:xmpmeta><rdf:Description>{secret}</rdf:Description></x:xmpmeta>")]);
        // A Display P3 profile: the pixels are converted to sRGB and no profile is carried forward.
        using var p3 = new SKBitmap(new SKImageInfo(800, 450, SKColorType.Rgba8888, SKAlphaType.Premul,
            SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb, SKColorSpaceXyz.DisplayP3)));
        p3.Erase(SKColors.Crimson);
        using var p3Image = SKImage.FromBitmap(p3);
        var withProfile = p3Image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
        Assert.Contains("iCCP", Encoding.Latin1.GetString(withProfile));

        foreach (var source in new[] { png, jpeg, withProfile })
        {
            var (output, result) = await ProcessAsync(source, MediaProfile.Gallery);
            Assert.Null(result.RejectionCode);
            foreach (var file in Directory.EnumerateFiles(output, "*.webp"))
            {
                var bytes = await File.ReadAllBytesAsync(file);
                Assert.DoesNotContain(secret, Encoding.Latin1.GetString(bytes));
                Assert.All(TestImages.WebpChunks(bytes), chunk =>
                    Assert.DoesNotContain(chunk, new[] { "EXIF", "XMP ", "ICCP" }));
            }
        }
    }

    [Theory]
    [InlineData(6, 200, 400, true)]
    [InlineData(8, 200, 400, false)]
    [InlineData(3, 400, 200, false)]
    [InlineData(1, 400, 200, true)]
    public async Task Exif_orientation_is_applied_before_the_metadata_is_dropped(
        ushort orientation, int width, int height, bool redFirst)
    {
        // Red on the left and blue on the right, as stored.
        var jpeg = TestImages.WithExifOrientation(TestImages.SplitJpeg(400, 200, SKColors.Red, SKColors.Blue),
            orientation);

        var (output, result) = await ProcessAsync(jpeg, MediaProfile.Gallery);

        Assert.Equal((width, height), (result.Inventory!.SourceWidth, result.Inventory.SourceHeight));
        await ProcessedMediaVerifier.VerifyAsync(output, MediaProfile.Gallery, 400, 200);
        using var full = SKBitmap.Decode(Path.Combine(output, "full.webp"));
        Assert.Equal((width, height), (full.Width, full.Height));
        // 6 turns the image clockwise (red ends on top), 8 anticlockwise (blue on top), 3 half a turn.
        var first = width > height ? full.GetPixel(width / 8, height / 2) : full.GetPixel(width / 2, height / 8);
        Assert.True(redFirst ? first.Red > 200 && first.Blue < 60 : first.Blue > 200 && first.Red < 60,
            $"orientation {orientation}: {first}");
    }

    [Fact]
    public async Task A_bomb_is_refused_from_its_header_without_decoding()
    {
        var bomb = TestImages.PngBomb(60_000, 60_000);

        var started = DateTime.UtcNow;
        var (output, result) = await ProcessAsync(bomb, MediaProfile.Gallery);

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
        Assert.Equal(MediaRejectedException.Dimensions, result.RejectionCode);
        Assert.Equal([ProcessedMediaVerifier.RejectionFile], Directory.EnumerateFiles(output).Select(Path.GetFileName));
        Assert.Equal(new ProcessedMedia(null, MediaRejectedException.Dimensions),
            await ProcessedMediaVerifier.VerifyAsync(output, MediaProfile.Gallery, 60_000, 60_000));
    }

    [Fact]
    public async Task A_photo_with_data_after_its_end_becomes_the_photo_alone()
    {
        var photo = TestImages.Jpeg(640, 360);
        var (plain, _) = await ProcessAsync(photo, MediaProfile.Gallery);
        var (output, result) = await ProcessAsync([.. photo, .. TestImages.Jpeg(320, 180, SKColors.Red)],
            MediaProfile.Gallery);

        Assert.Null(result.RejectionCode);
        foreach (var rendition in result.Inventory!.Renditions.Select(r => ProcessedMediaVerifier.FileName(r.Name)))
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(plain, rendition)),
                await File.ReadAllBytesAsync(Path.Combine(output, rendition)));
    }

    [Fact]
    public async Task Damaged_pixel_data_is_refused_as_an_invalid_image()
    {
        var png = TestImages.Png(640, 360);
        var idat = Encoding.Latin1.GetString(png).IndexOf("IDAT", StringComparison.Ordinal);
        for (var i = idat + 10; i < idat + 60; i++)
            png[i] ^= 0x5A;

        var (_, result) = await ProcessAsync(png, MediaProfile.Gallery);

        Assert.Equal(MediaRejectedException.Invalid, result.RejectionCode);
    }

    [Theory]
    [InlineData("animated")]
    [InlineData("polyglot")]
    [InlineData("svg")]
    [InlineData("small")]
    public async Task The_processor_repeats_every_header_check(string kind)
    {
        var (bytes, code) = kind switch
        {
            "animated" => (TestImages.AnimatedWebp(640, 360), MediaRejectedException.Invalid),
            "polyglot" => ([.. TestImages.Png(640, 360), .. "PK\u0005\u0006"u8.ToArray()], MediaRejectedException.Invalid),
            "svg" => ("<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray(), MediaRejectedException.Unsupported),
            _ => (TestImages.Png(100, 100), MediaRejectedException.Dimensions)
        };

        var (_, result) = await ProcessAsync(bytes, MediaProfile.Gallery);

        Assert.Equal(code, result.RejectionCode);
    }

    [Fact]
    public async Task The_verifier_refuses_outputs_that_are_not_exactly_what_it_expects()
    {
        var source = TestImages.Png(1280, 720);

        // An unexpected extra file.
        var (extra, _) = await ProcessAsync(source, MediaProfile.Gallery);
        await File.WriteAllTextAsync(Path.Combine(extra, "index.html"), "<script>alert(1)</script>");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ProcessedMediaVerifier.VerifyAsync(extra, MediaProfile.Gallery, 1280, 720));

        // A rendition swapped after the inventory was written.
        var (swapped, _) = await ProcessAsync(source, MediaProfile.Gallery);
        File.Copy(Path.Combine(swapped, "preview.webp"), Path.Combine(swapped, "thumb.webp"), overwrite: true);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ProcessedMediaVerifier.VerifyAsync(swapped, MediaProfile.Gallery, 1280, 720));

        // A rendition carrying an EXIF chunk, with an inventory that matches it.
        var (tagged, result) = await ProcessAsync(source, MediaProfile.Gallery);
        var thumb = await File.ReadAllBytesAsync(Path.Combine(tagged, "thumb.webp"));
        var withExif = TestImages.ExtendedWebp(thumb, 480, 270, 0x08, TestImages.Chunk("EXIF", "MM"u8.ToArray()));
        await RewriteAsync(tagged, result.Inventory!, "thumb", withExif);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ProcessedMediaVerifier.VerifyAsync(tagged, MediaProfile.Gallery, 1280, 720));

        // Renditions for a different upload.
        var (other, _) = await ProcessAsync(source, MediaProfile.Gallery);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ProcessedMediaVerifier.VerifyAsync(other, MediaProfile.Gallery, 1920, 1080));

        // Logo renditions where gallery ones were expected.
        var (logo, _) = await ProcessAsync(TestImages.Png(1280, 720), MediaProfile.Logo);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ProcessedMediaVerifier.VerifyAsync(logo, MediaProfile.Gallery, 1280, 720));
    }

    [Fact]
    public async Task A_rejection_reaches_the_publisher_only_with_a_known_code()
    {
        var directory = Path.Combine(scratch, "rejection");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, ProcessedMediaVerifier.RejectionFile),
            JsonSerializer.Serialize(new MediaRejection("<img src=x onerror=alert(1)>")));

        var result = await ProcessedMediaVerifier.VerifyAsync(directory, MediaProfile.Gallery, 640, 360);

        Assert.Equal("processing-failed", result.RejectionCode);
        await File.WriteAllTextAsync(Path.Combine(directory, "full.webp"), "x");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ProcessedMediaVerifier.VerifyAsync(directory, MediaProfile.Gallery, 640, 360));
    }

    private async Task<(string Output, ProcessedMedia Result)> ProcessAsync(byte[] bytes, MediaProfile profile)
    {
        var name = Guid.NewGuid().ToString("N");
        var source = Path.Combine(scratch, name + ".source");
        await File.WriteAllBytesAsync(source, bytes);
        var output = Path.Combine(scratch, name);
        return (output, await MediaProcessor.ProcessAsync(source, output, profile));
    }

    private static async Task RewriteAsync(string directory, MediaInventory inventory, string name, byte[] bytes)
    {
        await File.WriteAllBytesAsync(Path.Combine(directory, name + ".webp"), bytes);
        var renditions = inventory.Renditions.Select(r => r.Name == name
            ? r with { Bytes = bytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) }
            : r).ToList();
        await File.WriteAllTextAsync(Path.Combine(directory, ProcessedMediaVerifier.InventoryFile),
            JsonSerializer.Serialize(inventory with { Renditions = renditions }, ProcessedMediaVerifier.Json));
    }
}
