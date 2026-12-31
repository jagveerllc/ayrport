using System.Net;
using System.Text;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Format;
using Ayrport.Processor;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Publishing;

/// <summary>The processor in its Job, which has two signed addresses and nothing else.</summary>
public sealed class RemotePackageProcessorTests
{
    private const string Signed = "https://storage.googleapis.com/ayrport-test/object?X-Goog-Signature=abc";

    [Theory, InlineData(true), InlineData(false)]
    public async Task Stores_what_the_check_makes_of_the_file(bool right)
    {
        var file = right ? CheckedFiles.Work(files: ("game.js", "game();"u8.ToArray())) : "no work here"u8.ToArray();

        var (type, stored) = await StoreAsync(() => new MemoryStream(file));

        Assert.Equal("application/x-tar", type);
        Assert.Equal(right ? ["files/index.html", "files/cover.png", "files/game.js"] : [PackageRejection.FileName],
            CheckedFiles.Untar(stored).Select(entry => entry.Name));
    }

    /// <summary>Nothing says how large it is, and it never ends.</summary>
    [Fact]
    public async Task A_file_over_the_limit_is_refused_while_it_is_read()
    {
        Endless? source = null;
        var (_, stored) = await StoreAsync(() => source = new Endless());

        var rejection = Assert.Single(CheckedFiles.Untar(stored));
        Assert.Equal((PackageRejection.FileName, """{"code":"package-too-large"}"""),
            (rejection.Name, Encoding.UTF8.GetString(rejection.Data)));
        Assert.InRange(source!.Taken, new AyrLimits().File, new AyrLimits().File + 1024 * 1024);
    }

    [Fact]
    public async Task The_trusted_side_has_room_for_what_the_most_files_with_the_longest_names_need()
    {
        var limits = new AyrLimits();
        // The page and the cover are two of them, and the list of the longest names has to fit in the largest list.
        var folder = string.Join('/', Enumerable.Repeat(new string('a', 114), 2));
        var files = Enumerable.Range(0, limits.Entries - 4).Select(n => ($"{folder}/{n:D4}.txt", Array.Empty<byte>())).ToArray();

        var (_, stored) = await StoreAsync(() => new MemoryStream(CheckedFiles.Work(files: files)));

        // A file's content adds its own size and at most 511 bytes to fill its last block.
        Assert.InRange(stored.LongLength, 2L * 1024 * 1024, ProcessorOutput.MaxBytes - limits.Unpacked - 511L * limits.Entries);
    }

    [Theory]
    [InlineData("https://evil.example/object?X-Goog-Signature=abc")]
    [InlineData("http://storage.googleapis.com/bucket/object?X-Goog-Signature=abc")]
    [InlineData("https://storage.googleapis.com/bucket/object")]
    [InlineData("https://user@storage.googleapis.com/bucket/object?X-Goog-Signature=abc")]
    public async Task Rejects_a_non_gcs_capability_before_network_access(string address)
    {
        using var handler = new Handler((_, _) => throw new InvalidOperationException("Network must not be reached."));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            RemotePackageProcessor.ProcessAsync(address, Signed, CancellationToken.None, handler));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            RemotePackageProcessor.ProcessAsync(Signed, address, CancellationToken.None, handler));
    }

    private static async Task<(string? Type, byte[] Stored)> StoreAsync(Func<Stream> source)
    {
        (string?, byte[])? stored = null;
        using var handler = new Handler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(source()) };
            Assert.Equal(HttpMethod.Put, request.Method);
            stored = (request.Content!.Headers.ContentType?.MediaType, await request.Content.ReadAsByteArrayAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        await RemotePackageProcessor.ProcessAsync(Signed, Signed, CancellationToken.None, handler);
        return stored!.Value;
    }

    private sealed class Endless : Stream
    {
        public long Taken { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Taken; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Taken += count;
            return count;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => send(request, ct);
    }
}
