using System.IO.Compression;
using System.Text;
using Ayrport.Api.Delivery;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Microsoft.AspNetCore.Http;

namespace Ayrport.Tests.Publishing;

/// <summary>The Brotli copies trusted code makes of a verified release (<see cref="ReleaseEncodings"/>).</summary>
public sealed class ReleaseEncodingsTests
{
    [Theory]
    [InlineData("application/wasm", 40_000_000, true)]
    [InlineData("application/octet-stream", 2048, true)]
    [InlineData("application/json", 1024, true)]
    [InlineData("text/html", 1023, false)]
    [InlineData("image/png", 500_000, false)]
    [InlineData("audio/ogg", 3_000_000, false)]
    [InlineData("font/woff2", 90_000, false)]
    [InlineData("application/zip", 90_000, false)]
    public void Only_files_that_could_shrink_are_candidates(string type, long bytes, bool candidate) =>
        Assert.Equal(candidate, ReleaseEncodings.IsCandidate(new ReleaseFile("a", bytes, Sha('a'), type)));

    [Fact]
    public void Small_files_get_the_best_quality_until_the_release_has_spent_its_budget_on_it()
    {
        var files = new List<ReleaseFile>
        {
            new("index.wasm", 30_000_000, Sha('a'), "application/wasm"),
            new("index.js", 300_000, Sha('b'), "text/javascript"),
            new("tiny.txt", 10, Sha('c'), "text/plain"),
            new("cover.webp", 200_000, Sha('d'), "image/webp")
        };
        // After index.js, seven 1 MiB scripts still fit the best-quality budget; the last two get the fast one.
        for (var i = 0; i < 9; i++)
            files.Add(new($"chunk-{i}.js", ReleaseEncodings.SmallFileBytes, Sha('e'), "text/javascript"));
        files.Add(new("last.js", 100, Sha('f'), "text/javascript"));

        var plan = ReleaseEncodings.Plan(files).ToDictionary(p => p.File.Path, p => p.Quality);

        Assert.Equal(ReleaseEncodings.FastQuality, plan["index.wasm"]);
        Assert.Equal(ReleaseEncodings.BestQuality, plan["index.js"]);
        Assert.False(plan.ContainsKey("tiny.txt"));
        Assert.False(plan.ContainsKey("cover.webp"));
        Assert.False(plan.ContainsKey("last.js"));
        Assert.Equal(7, Enumerable.Range(0, 9).Count(i => plan[$"chunk-{i}.js"] == ReleaseEncodings.BestQuality));
        Assert.Equal(ReleaseEncodings.FastQuality, plan["chunk-7.js"]);
        Assert.Equal(ReleaseEncodings.FastQuality, plan["chunk-8.js"]);
    }

    [Theory]
    [InlineData(ReleaseEncodings.FastQuality)]
    [InlineData(ReleaseEncodings.BestQuality)]
    public async Task A_copy_decodes_to_the_exact_bytes(int quality)
    {
        // Larger than the encoder's buffers, so the stream crosses several blocks.
        var original = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 40_000)
            .Select(i => $"function f{i}(x) {{ return x * {i % 97}; }}\n")));
        using var compressed = new MemoryStream();
        await ReleaseEncodings.CompressAsync(new MemoryStream(original), compressed, quality, CancellationToken.None);

        Assert.True(compressed.Length * 5 < original.Length);
        compressed.Position = 0;
        using var decoded = new MemoryStream();
        await using (var brotli = new BrotliStream(compressed, CompressionMode.Decompress))
            await brotli.CopyToAsync(decoded);
        Assert.Equal(original, decoded.ToArray());
    }

    [Fact]
    public async Task An_empty_file_still_makes_a_valid_stream()
    {
        using var compressed = new MemoryStream();
        await ReleaseEncodings.CompressAsync(new MemoryStream(), compressed, ReleaseEncodings.FastQuality,
            CancellationToken.None);
        compressed.Position = 0;
        await using var brotli = new BrotliStream(compressed, CompressionMode.Decompress);
        Assert.Equal(-1, brotli.ReadByte());
    }

    [Fact]
    public async Task Only_copies_that_save_a_tenth_are_kept_and_the_scratch_directory_goes()
    {
        var root = Path.Combine(Path.GetTempPath(), "ayrport-encodings-" + Guid.NewGuid().ToString("N"));
        var scratch = root + ".scratch";
        Directory.CreateDirectory(Path.Combine(root, "data"));
        try
        {
            var text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("level data, level data. ", 2000)));
            var noise = new byte[64 * 1024];
            new Random(7).NextBytes(noise);
            await File.WriteAllBytesAsync(Path.Combine(root, "index.js"), text);
            await File.WriteAllBytesAsync(Path.Combine(root, "data", "noise.bin"), noise);
            await File.WriteAllBytesAsync(Path.Combine(root, "cover.png"), text);
            var files = new[]
            {
                new ReleaseFile("index.js", text.Length, Sha('a'), "text/javascript"),
                new ReleaseFile("data/noise.bin", noise.Length, Sha('b'), "application/octet-stream"),
                new ReleaseFile("cover.png", text.Length, Sha('c'), "image/png")
            };
            var kept = new Dictionary<string, byte[]>();

            var sizes = await ReleaseEncodings.EncodeAsync(root, files, scratch, async (file, temporary, ct) =>
            {
                Assert.StartsWith(scratch, temporary);
                var bytes = await File.ReadAllBytesAsync(temporary, ct);
                lock (kept) kept[file.Path] = bytes;
            }, CancellationToken.None);

            Assert.Equal(["index.js"], sizes.Keys);
            Assert.Equal(kept["index.js"].Length, sizes["index.js"]);
            Assert.False(Directory.Exists(scratch));
            await using var brotli = new BrotliStream(new MemoryStream(kept["index.js"]), CompressionMode.Decompress);
            using var decoded = new MemoryStream();
            await brotli.CopyToAsync(decoded);
            Assert.Equal(text, decoded.ToArray());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("gzip, deflate, br, zstd", true)]
    [InlineData("BR", true)]
    [InlineData("br;q=0.5, gzip", true)]
    [InlineData("gzip, br;q=0", false)]
    [InlineData("gzip, deflate", false)]
    [InlineData("*", false)]
    [InlineData("", false)]
    [InlineData("brotli", false)]
    public void Brotli_is_sent_only_when_the_request_accepts_it(string header, bool accepted)
    {
        var context = new DefaultHttpContext();
        if (header.Length > 0) context.Request.Headers.AcceptEncoding = header;
        Assert.Equal(accepted, ReleaseFiles.AcceptsBrotli(context.Request));
    }

    private static string Sha(char c) => new(c, 64);
}
