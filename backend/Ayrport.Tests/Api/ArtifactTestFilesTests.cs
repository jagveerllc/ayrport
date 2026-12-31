using System.Text.Json;
using Ayrport.Api.Delivery;
using Ayrport.Application.Works;
using Microsoft.AspNetCore.Http;

namespace Ayrport.Tests.Api;

public sealed class ArtifactTestFilesTests
{
    [Theory]
    [InlineData("http", 80, "")]
    [InlineData("https", 443, "")]
    [InlineData("https", null, "")]
    [InlineData("http", 8080, ":8080")]
    [InlineData("https", 8443, ":8443")]
    public void Studio_test_origin_matches_browser_port_serialization(string scheme, int? port, string suffix)
    {
        var settings = new GameDeliverySettings(Microsoft.Extensions.Options.Options.Create(new GameDeliveryOptions
        {
            Scheme = scheme, RootDomain = "tests.example", Port = port, AppOrigin = "https://app.example"
        }));
        var id = Guid.NewGuid();
        var expected = $"{scheme}://t-{id:N}.tests.example{suffix}";
        Assert.Equal(expected, ArtifactTests.Origin(settings, id));
        Assert.NotEqual(expected, ArtifactTests.Origin(settings, Guid.NewGuid()));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("Preview", true)]
    [InlineData(null, true)]
    public void A_private_test_checks_the_preview_document_before_issuing_a_ticket(string? text, bool valid)
    {
        const string path = "previews/intro/index.html";
        var content = JsonSerializer.SerializeToElement(new
        {
            kit = "artifact-v1", recipe = "static-v1",
            files = new object[]
            {
                new { path = "index.html", text = "Main" },
                new { path = "ayrport-game.json", text = """
                    {"schemaVersion":3,"runtime":"web","entrypoint":"index.html",
                     "previews":[{"slug":"intro","mode":"view","durationSeconds":10,"title":"Intro"}]}
                    """ },
                text == null ? new { path, sha256 = new string('a', 64) } : new { path, text }
            }
        });
        var draft = new WorkDraft(content, null, Guid.NewGuid(), DateTimeOffset.UtcNow, "1", []);
        Assert.Equal(valid, ArtifactTests.CanTest(draft));
    }

    [Theory]
    [InlineData("GET", "index.html", true)]
    [InlineData("HEAD", "media/title.webm", true)]
    [InlineData("POST", "index.html", false)]
    [InlineData("GET", "api/settings", false)]
    [InlineData("GET", "MCP/tools", false)]
    [InlineData("HEAD", "__session", false)]
    [InlineData("GET", "__launch", false)]
    [InlineData("HEAD", "release-inventory.json", false)]
    public void A_test_origin_has_only_ordinary_file_reads(string method, string path, bool allowed)
    {
        var request = new DefaultHttpContext().Request;
        request.Method = method;
        Assert.Equal(allowed, ArtifactTestFiles.MayRead(request, path));
        request.Headers["Sec-Fetch-Dest"] = "serviceworker";
        Assert.False(ArtifactTestFiles.MayRead(request, path));
        request.Headers["Sec-Fetch-Dest"] = "worker";
        Assert.False(ArtifactTestFiles.MayRead(request, path));
        request.Headers.Remove("Sec-Fetch-Dest");
        request.Headers["Service-Worker"] = "script";
        Assert.False(ArtifactTestFiles.MayRead(request, path));
    }

    [Fact]
    public async Task Parallel_asset_fetches_wait_in_order_and_canceled_waiters_release_the_queue()
    {
        using var queue = ArtifactTestFiles.CreateBinaryQueue();
        using var first = queue.AttemptAcquire();
        using var second = queue.AttemptAcquire();
        Assert.True(first.IsAcquired && second.IsAcquired);
        using var canceled = new CancellationTokenSource();
        var third = queue.AcquireAsync(1, canceled.Token).AsTask();
        var fourth = queue.AcquireAsync().AsTask();
        Assert.False(third.IsCompleted || fourth.IsCompleted);
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => third);
        first.Dispose();
        using var next = await fourth.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(next.IsAcquired);
    }

    [Fact]
    public void Head_reports_the_object_metadata_without_sending_a_body()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "HEAD";
        context.Request.Headers.Range = "bytes=1-5";
        using var body = new MemoryStream();
        context.Response.Body = body;
        Assert.True(ArtifactTestFiles.Head(context, "video/webm", 512));
        Assert.Equal(200, context.Response.StatusCode);
        Assert.Equal(512L, context.Response.ContentLength);
        Assert.Equal("video/webm", context.Response.ContentType);
        Assert.Equal("bytes", context.Response.Headers.AcceptRanges.ToString());
        Assert.Equal(0L, body.Length);
    }

    [Fact]
    public void The_test_ends_if_the_draft_release_or_asset_set_changes()
    {
        var revision = Guid.NewGuid();
        var content = JsonSerializer.SerializeToElement(new
        {
            kit = "artifact-v1",
            recipe = "static-v1",
            files = new[] { new { path = "index.html", text = "<h1>Testing</h1>" } }
        });
        var draft = new WorkDraft(content, null, revision, DateTimeOffset.UtcNow, "4", []);
        bool Current(WorkDraft? edited, long counter = 4) =>
            ArtifactTestFiles.Current(new DraftSnapshot(edited, counter), revision, 4);
        Assert.True(Current(draft));
        Assert.False(Current(null));
        Assert.False(Current(draft, 5));
        Assert.False(Current(draft with { Revision = Guid.NewGuid() }));
        Assert.False(Current(draft with { ReleaseRevision = "3" }));
        Assert.False(Current(draft with { Files = [new string('a', 64)] }));
    }
}
