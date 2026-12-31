using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using Ayrport.Application.Publishing;
using Ayrport.Processor;

namespace Ayrport.Tests.Publishing;

public sealed class RemotePackageProcessorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Signed_url_mode_uploads_a_flat_validated_tar(bool pageAlone)
    {
        byte[] archive;
        await using (var stream = new MemoryStream())
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                Write(zip, "ayrport-game.json", "{\"schemaVersion\":3,\"runtime\":\"web\",\"entrypoint\":\"index.html\"}");
                Write(zip, "index.html", "<html>game</html>");
                if (!pageAlone)
                {
                    Write(zip, "index.js", "game();");
                    Write(zip, "index.wasm", "wasm");
                    Write(zip, "index.pck", "pck");
                }
            }
            archive = stream.ToArray();
        }
        byte[]? uploaded = null;
        using var handler = new Handler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) };
            if (request.Method == HttpMethod.Put)
            {
                uploaded = await request.Content!.ReadAsByteArrayAsync(ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
        });
        const string signed = "https://storage.googleapis.com/ayrport-test/object?X-Goog-Signature=abc";
        await RemotePackageProcessor.ProcessAsync(signed, signed, CancellationToken.None, handler);

        Assert.NotNull(uploaded);
        using var tar = new TarReader(new MemoryStream(uploaded));
        var names = new List<string>();
        TarEntry? entry;
        while ((entry = tar.GetNextEntry()) is not null) names.Add(entry.Name);
        string[] page = ["release-inventory.json", "ayrport-game.json", "index.html"];
        Assert.Equal(pageAlone ? page : [.. page, "index.js", "index.wasm", "index.pck"], names);
    }

    /// <summary>Stress JSON escaping with & for inventory bounds, or use a portable character for real uploads.</summary>
    internal static string LongestPath(int number, char fill = '&')
    {
        var name = new string(fill, PackagePath.MaxNameBytes);
        return $"{name}/a/{name[..^5]}{number:D4}";
    }

    [Fact]
    public async Task The_tar_limit_leaves_room_for_the_most_files_with_the_longest_paths()
    {
        await using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "index.html", "x");
            Write(zip, "ayrport-game.json", WorkPackageInspectorTests.WebManifest);
            for (var i = 2; i < WorkPackageInspector.MaxFiles; i++)
                Write(zip, LongestPath(i, 'a'), "x");
        }
        long uploaded = 0;
        using var handler = new Handler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive.ToArray()) };
            uploaded = (await request.Content!.ReadAsByteArrayAsync(ct)).LongLength;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        const string signed = "https://storage.googleapis.com/ayrport-test/object?X-Goog-Signature=abc";
        await RemotePackageProcessor.ProcessAsync(signed, signed, CancellationToken.None, handler);

        // A file's content adds its own size and at most 511 bytes of padding, which these files have already.
        Assert.InRange(uploaded, 4L * 1024 * 1024, RemotePackageProcessor.TarOverheadBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refused_package_uploads_a_tar_of_its_rejection_alone(bool tooLarge)
    {
        byte[] archive;
        await using (var stream = new MemoryStream())
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                Write(zip, "readme.txt", "no game here");
            archive = stream.ToArray();
        }
        byte[]? uploaded = null;
        using var handler = new Handler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                var content = new ByteArrayContent(archive);
                // A source that says it is larger than the limit is refused before it is read.
                if (tooLarge)
                    content.Headers.ContentLength = WorkPackageInspector.MaxArchiveBytes + 1;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
            uploaded = await request.Content!.ReadAsByteArrayAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        const string signed = "https://storage.googleapis.com/ayrport-test/object?X-Goog-Signature=abc";
        await RemotePackageProcessor.ProcessAsync(signed, signed, CancellationToken.None, handler);

        using var tar = new TarReader(new MemoryStream(uploaded!));
        var entry = tar.GetNextEntry()!;
        Assert.Equal("package-rejection.json", entry.Name);
        using var reader = new StreamReader(entry.DataStream!);
        Assert.Equal(tooLarge ? "{\"code\":\"package-too-large\"}" : "{\"code\":\"package-missing-index\"}",
            await reader.ReadToEndAsync());
        Assert.Null(tar.GetNextEntry());
    }

    [Fact]
    public async Task Rejects_a_non_gcs_capability_before_network_access()
    {
        using var handler = new Handler((_, _) =>
            Task.FromException<HttpResponseMessage>(new Exception("Network must not be reached.")));
        await Assert.ThrowsAsync<ArgumentException>(() => RemotePackageProcessor.ProcessAsync(
            "https://evil.example/object?X-Goog-Signature=abc",
            "https://storage.googleapis.com/bucket/object?X-Goog-Signature=abc",
            CancellationToken.None, handler));
    }

    private static void Write(ZipArchive archive, string path, string contents)
    {
        using var writer = new StreamWriter(archive.CreateEntry(path).Open());
        writer.Write(contents);
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => send(request, ct);
    }
}
