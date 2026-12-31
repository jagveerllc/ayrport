using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Api.Delivery;
using Ayrport.Application.Asks;
using Ayrport.Format;
using Ayrport.Infrastructure.Works;
using Ayrport.Tests.Retention;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ayrport.Tests.Asks;

public sealed class WorkPlayerTests
{
    [Fact]
    public void A_report_says_for_each_screen_how_far_it_came_and_what_went_wrong()
    {
        var screens = WorkPlayer.Read("""
            { "runs": [
              { "screen": "wide", "played": "alone", "started": true, "finished": { "result": "won" }, "pictures": [{ "name": "start", "text": "A shore" }],
                "problems": [{ "kind": "error", "severity": "error", "text": "moon is not defined", "file": "main.js", "line": 4, "rule": "PLAY-1" },
                  { "kind": "small", "severity": "warning", "text": "A small button" }] },
              { "screen": "wide", "played": "again", "started": true, "problems": [{ "kind": "error", "severity": "error", "text": "It starts anew" }] },
              { "screen": "wide", "preview": "short", "played": "alone", "started": true, "problems": [{ "kind": "end", "severity": "error", "text": "It has no end" }] },
              { "screen": "sideways", "played": "alone", "started": false, "problems": [{ "kind": "end", "severity": "error", "text": "It has no end" }] } ] }
            """);
        Assert.Equal([("wide", true, "won"), ("phone", false, null)], screens.Select(screen => (screen.Screen, screen.Started, screen.End)));
        Assert.Equal(["moon is not defined (main.js:4) [PLAY-1]", "Opened again with what it saved: It starts anew", "The preview “short”: It has no end"], screens[0].Errors);
        Assert.Equal(["start: A shore"], screens[0].Seen);
        // That the whole work has no end is said once, by `End`.
        Assert.Empty(screens[1].Errors);
    }

    [Fact]
    public void Words_of_a_work_stay_short()
    {
        var problems = string.Join(',', Enumerable.Range(0, 50).Select(at => $$"""{ "kind": "error", "severity": "error", "text": "{{at}}{{new string('x', 9000)}}" }"""));
        var screen = Assert.Single(WorkPlayer.Read($$"""{ "runs": [{ "screen": "wide", "played": "alone", "started": true, "problems": [{{problems}}] }] }"""));
        Assert.Equal((20, 500), (screen.Errors.Count, screen.Errors.Max(error => error.Length)));
        Assert.Throws<InvalidDataException>(() => WorkPlayer.Read("""{ "runs": [{ "screen": "wide", "played": "again", "started": true }] }"""));
    }

    [Fact]
    public async Task One_person_has_one_worker_at_a_time()
    {
        var clock = new TestClock(DateTimeOffset.UnixEpoch);
        var (turns, worker) = (new BuildTurns(clock), new Worker());
        var config = new ConfigurationManager { ["ArtifactBuilds:Gateway"] = "https://builds.example/", ["ArtifactBuilds:Token"] = "test" };
        var player = new WorkPlayer(null!, new(config, worker), new(null!, null!, clock), turns, clock, NullLogger<WorkPlayer>.Instance);
        var project = JsonSerializer.SerializeToElement(new { files = new[] { new { path = "index.html", text = "A shore" } } });
        Task<IReadOnlyList<PlayedScreen>?> PlayAsync(string subject) => player.PlayAsync(subject, Guid.NewGuid(), project);

        // What is being built for somebody doesn't count here.
        using var build = turns.Begin("mara", out _);
        var first = PlayAsync("mara");
        await worker.Asked.WaitAsync();
        var second = PlayAsync("mara");
        Assert.Equal((1, false), (worker.Playing, second.IsCompleted));
        var other = PlayAsync("jon");
        await worker.Asked.WaitAsync();
        Assert.Equal(2, worker.Playing);
        worker.Free.Release(2);
        Assert.NotNull(await first);
        Assert.NotNull(await other);
        // It asks again after two seconds.
        worker.Free.Release();
        Assert.NotNull(await second);
    }

    /// <summary>A gateway whose workers end when the test says so.</summary>
    private sealed class Worker : HttpMessageHandler, IHttpClientFactory
    {
        public SemaphoreSlim Asked { get; } = new(0);
        public SemaphoreSlim Free { get; } = new(0);
        public int Playing;

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Playing);
            Asked.Release();
            await Free.WaitAsync(ct);
            using var report = new MemoryStream();
            using (var archive = new ZipArchive(report, ZipArchiveMode.Create))
            {
                await using var entry = archive.CreateEntry("report.json").Open();
                await entry.WriteAsync("""{ "runs": [{ "screen": "wide", "played": "alone", "started": true }] }"""u8.ToArray(), ct);
            }
            var body = new ByteArrayContent(report.ToArray());
            body.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            return new(HttpStatusCode.OK) { Content = body };
        }
    }

    [Fact]
    public async Task Who_made_it_is_not_asked_before_a_test()
    {
        const string contents = """{ "format": "1.0", "title": "A shore", "description": " ", "creators": [{ "name": "" }], "entry": "index.html" }""";
        List<AyrPart> parts = [AyrPart.Of("ayr.json", Encoding.UTF8.GetBytes(contents)), AyrPart.Of("index.html", "<!doctype html><title>A shore</title>"u8.ToArray())];
        ProjectParts.LeaveOutMakers(parts, contents, Guid.NewGuid());
        var list = JsonNode.Parse(await TextAsync(parts.Single(part => part.Name == "ayr.json")))!;
        // What it is called is the work's own, and what is missing isn't a mistake yet.
        Assert.Equal(("A shore", "A test", "A test"), (list["title"]!.ToString(), list["description"]!.ToString(), list["creators"]![0]!["name"]!.ToString()));
        await AyrPack.CheckAsync(parts, CancellationToken.None);
    }

    private static async Task<string> TextAsync(AyrPart part)
    {
        await using var stream = await part.OpenAsync(CancellationToken.None);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}
