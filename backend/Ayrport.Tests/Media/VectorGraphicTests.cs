using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Media;
using Ayrport.Domain.Media;
using Ayrport.Processor;
using SkiaSharp;

namespace Ayrport.Tests.Media;

public sealed class VectorGraphicTests
{
    internal static readonly byte[] Mobile = """
        <?xml version="1.0"?>
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 200 100">
          <!-- private notes -->
          <title>Sky &amp; sea</title><desc>Clouds drift.</desc>
          <defs><linearGradient id="sky" x1="0%" y1="0%" x2="0%" y2="100%">
            <stop stop-color="#004488" offset="0%"/><stop stop-color="#00bbcc" offset="100%"/>
          </linearGradient></defs>
          <rect width="200" height="100" fill="url(#sky)"/>
          <g opacity=".9" transform="translate(4 -2) rotate(-5 20 20) scale(1)">
            <animateTransform attributeName="transform" type="translate" values="0 0;25 1;0 0" dur="12s" repeatCount="indefinite"/>
            <path d="M10 20h5v-2Q19 9 21 8C25 7 30 3 36 7A5 5 0 0 1 41 6L42 18Z M45 22l3 1" stroke="white"
              stroke-width="2" stroke-linecap="round" stroke-linejoin="round" fill="#ddd">
              <animate attributeName="opacity" from="0" to="1" dur="2000ms" begin="-1s" fill="freeze"/>
            </path>
          </g>
        </svg>
        """u8.ToArray();

    private static byte[] Drawing(string body) => Encoding.UTF8.GetBytes(
        $"<svg xmlns='http://www.w3.org/2000/svg' width='100px' height='60'><circle r='2'/>{body}</svg>");

    [Theory]
    [InlineData("title")]
    [InlineData("desc")]
    public void Comments_cannot_split_a_long_description(string element)
    {
        var value = new string('a', 2048);
        VectorGraphic.Read(Drawing($"<{element}>{value}</{element}>"));
        Assert.Throws<MediaRejectedException>(() => VectorGraphic.Read(Drawing($"<{element}>{value}<!-- -->b</{element}>")));
    }

    [Fact]
    public void Static_and_moving_drawings_have_stable_dimensions_and_canonical_bytes()
    {
        var still = VectorGraphic.Read(Drawing("<ellipse rx='5' ry='2' fill='blue'/>"));
        Assert.Equal(ImageFormat.Svg, still.Header.Format);
        Assert.Equal((100, 60), (still.Header.Width, still.Header.Height));
        Assert.Contains("viewBox=\"0 0 100 60\"", still.Poster());
        var moving = VectorGraphic.Read(Mobile);
        Assert.Equal(ImageFormat.SvgAnim, moving.Header.Format);
        Assert.Equal((200, 100), (moving.Header.Width, moving.Header.Height));
        Assert.Equal(moving.Canonical, VectorGraphic.Read(moving.Canonical).Canonical);
        var xml = Encoding.UTF8.GetString(moving.Canonical);
        Assert.Contains("<animateTransform", xml);
        Assert.Contains("Sky &amp; sea", xml);
        Assert.DoesNotContain("private notes", xml);
        Assert.DoesNotContain("animate", moving.Poster());
        Assert.True(VectorGraphic.LooksLikeXml([..Encoding.UTF8.GetPreamble(), .." \n<svg"u8]));
        Assert.Throws<MediaRejectedException>(() => ImageHeaderInspector.Inspect(Mobile, MediaProfile.Gallery));
        Assert.Throws<MediaRejectedException>(() => ImageHeaderInspector.Inspect(Mobile, MediaProfile.Logo));
    }

    [Theory]
    [InlineData("<script>alert(42)</script>")]
    [InlineData("<style>@import 'file:///path';</style>")]
    [InlineData("<g onclick='doSomething()'/>")]
    [InlineData("<g style='fill:red'/>")]
    [InlineData("<g xml:base='https://example.org'/>")]
    [InlineData("<path d='M0 1' filter='url(#blur)'/>")]
    [InlineData("<image href='data:image/png;base64,xx'/>")]
    [InlineData("<use href='#repeat'/>")]
    [InlineData("<g fill='url(https://example.org/ink)'/>")]
    [InlineData("<g fill='u&#114;l(file:///dir/ink)'/>")]
    [InlineData("<g stroke='url(#undefined)'/>")]
    [InlineData("<g fill='u\\72l(https://example.org)'/>")]
    [InlineData("<foreignObject><p>Hello!</p></foreignObject>")]
    [InlineData("<g xmlns='http://www.w3.org/1999/xhtml'/>")]
    [InlineData("<g xmlns:x='http://www.w3.org/1999/xlink' x:href='#shape'/>")]
    [InlineData("<title><![CDATA[secret]]></title>")]
    [InlineData("<?xml-stylesheet href='external.css'?>")]
    [InlineData("<circle r='NaN'/>")]
    [InlineData("<g transform='scale(1e400)'/>")]
    [InlineData("<path d='M 0 0L 2 1e500'/>")]
    [InlineData("<path d='M 0 0L 2'/>")]
    [InlineData("<path d='M5 5Q 2 1 L3 4'/>")]
    [InlineData("<g><set attributeName='href' to='javascript:x'/></g>")]
    [InlineData("<g><animate attributeName='href' values='1;2' dur='1s'/></g>")]
    [InlineData("<g><animate attributeName='opacity' values='0;1' begin='foo.click' dur='1s'/></g>")]
    [InlineData("<g><animate attributeName='opacity' values='0;1' dur='1ms'/></g>")]
    [InlineData("<g><animate attributeName='fill' values='red;url(file:///p)' dur='1s'/></g>")]
    [InlineData("<g><animateTransform attributeName='transform' type='translate' values='1;abc' dur='1s'/></g>")]
    public void Unsupported_elements_attributes_and_values_are_refused(string xml) =>
        Assert.Equal(MediaRejectedException.Invalid, Assert.Throws<MediaRejectedException>(
            () => VectorGraphic.Read(Drawing(xml))).Code);

    [Fact]
    public void Rejects_hostile_xml_and_large_or_deep_documents()
    {
        var dtd = "<!DOCTYPE svg [<!ENTITY x SYSTEM 'file:///example'>]>"u8.ToArray();
        Assert.Throws<MediaRejectedException>(() => VectorGraphic.Read([..dtd, ..Drawing("<title>&x;</title>")]));
        Assert.Throws<MediaRejectedException>(() => VectorGraphic.Read([..Mobile, (byte)0xff]));
        Assert.Throws<MediaRejectedException>(() => VectorGraphic.Read([..Mobile, ..Mobile]));
        Assert.Throws<MediaRejectedException>(() => VectorGraphic.Read(Drawing(
            string.Concat(Enumerable.Repeat("<g>", 32)) + string.Concat(Enumerable.Repeat("</g>", 32)))));
        Assert.Throws<MediaRejectedException>(() => VectorGraphic.Read(Drawing(
            string.Concat(Enumerable.Repeat("<circle r='1'/>", 4096)))));
        Assert.Throws<MediaRejectedException>(() => VectorGraphic.Read(Drawing("<g>" + string.Concat(
            Enumerable.Repeat("<animate attributeName='cy' values='0;1' dur='1s'/>", 257)) + "</g>")));
        Assert.Equal(MediaRejectedException.TooLarge, Assert.Throws<MediaRejectedException>(
            () => VectorGraphic.Read(new byte[WorkMediaLimits.MaxSvgBytes + 1])).Code);
        Assert.Equal(MediaRejectedException.Dimensions, Assert.Throws<MediaRejectedException>(
            () => VectorGraphic.Read(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Mobile)
                .Replace("0 0 200 100", "0 0 8000 8000")))).Code);
    }

    [Fact]
    public async Task Processor_draws_still_posters_and_verifier_distrusts_even_a_matching_worker_digest()
    {
        var scratch = Directory.CreateTempSubdirectory("ayrport-vector-");
        try
        {
            var path = Path.Combine(scratch.FullName, "source");
            var output = Path.Combine(scratch.FullName, "out");
            await File.WriteAllBytesAsync(path, Mobile);
            var result = await MediaProcessor.ProcessAsync(path, output, MediaProfile.Svg);
            Assert.Null(result.RejectionCode);
            var checkedOutput = await ProcessedMediaVerifier.VerifyAsync(output, MediaProfile.Svg, 200, 100,
                sourceFormat: ImageFormat.SvgAnim);
            Assert.Equal([("full", 200, 100), ("preview", 960, 480), ("thumb", 480, 270), ("tile", 480, 480)],
                checkedOutput.Inventory!.Renditions.Select(r => (r.Name, r.Width, r.Height)));
            using var bitmap = SKBitmap.Decode(Path.Combine(output, "preview.webp"));
            Assert.True(bitmap.GetPixel(480, 240).Blue > 100);
            Assert.True(bitmap.GetPixel(480, 40).Green < bitmap.GetPixel(480, 440).Green);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProcessedMediaVerifier.VerifyAsync(output, MediaProfile.Svg, 200, 100, sourceFormat: ImageFormat.Svg));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProcessedMediaVerifier.VerifyAsync(output, MediaProfile.Gallery, 200, 100));

            var file = Path.Combine(output, "full.svg");
            var untrusted = Encoding.UTF8.GetBytes((await File.ReadAllTextAsync(file)).Replace(
                "</svg>", "<script>window.close()</script></svg>"));
            await File.WriteAllBytesAsync(file, untrusted);
            var inventory = result.Inventory! with
            {
                Renditions = result.Inventory!.Renditions.Select(r => r.Name == "full" ? r with
                {
                    Bytes = untrusted.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(untrusted))
                } : r).ToArray()
            };
            await File.WriteAllTextAsync(Path.Combine(output, ProcessedMediaVerifier.InventoryFile),
                JsonSerializer.Serialize(inventory, ProcessedMediaVerifier.Json));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProcessedMediaVerifier.VerifyAsync(output, MediaProfile.Svg, 200, 100));
        }
        finally { scratch.Delete(true); }
    }
}
