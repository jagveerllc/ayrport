using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;

namespace Ayrport.Tests.Api;

/// <summary>
/// Everything a chat can make, from the tool to a published page: with the real processor, and with the files coming from
/// the tool, the chat and the upload link.
/// </summary>
public sealed class ConnectorSavesTests : IAsyncLifetime
{
    private const string Drawing = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1200 800"><rect width="1200" height="800" fill="#123"/></svg>""";
    private readonly ConnectorApi api = new();
    private readonly DirectoryInfo storage = Directory.CreateTempSubdirectory("ayrport-saves-");
    private TemporaryDatabase database = null!;
    private AyrportApiFactory app = null!;
    private HttpClient http = null!, visitor = null!;
    private McpClient mcp = null!;

    public async Task InitializeAsync()
    {
        if (!PostgresFactAttribute.IsConfigured) return;
        database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        app = api.Server(database.ConnectionString, storage.FullName);
        (http, visitor) = (app.CreateClient(), app.CreateClient());
        mcp = await ConnectorApi.ConnectAsync(http);
        await DbAsync(db => db.KnowAsync(ConnectorApi.Team));
    }

    public async Task DisposeAsync()
    {
        if (app is not null)
        {
            await mcp.DisposeAsync();
            await app.DisposeAsync();
            await database.DisposeAsync();
        }
        storage.Delete(recursive: true);
    }

    private Task<JsonElement> Call(string tool, object args) => ConnectorApi.CallAsync(mcp, tool, args);

    private async Task DbAsync(Func<AyrportDbContext, Task> action)
    {
        await using var scope = app.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<AyrportDbContext>());
    }

    private async Task<int> CountAsync<T>(Func<AyrportDbContext, IQueryable<T>> rows)
    {
        var count = 0;
        await DbAsync(async db => count = await rows(db).CountAsync());
        return count;
    }

    /// <summary>The workers of a server, until the version is ready or failed.</summary>
    private async Task<JsonElement> CheckedAsync(JsonElement saved)
    {
        var asked = new { titleId = saved.GetProperty("titleId").GetGuid(), uploadId = saved.GetProperty("uploadId").GetGuid() };
        BackgroundService[] workers =
        [
            ActivatorUtilities.CreateInstance<LocalProcessingWorker>(app.Services),
            ActivatorUtilities.CreateInstance<AudioProcessing>(app.Services),
            ActivatorUtilities.CreateInstance<PendingWorkProcessing>(app.Services)
        ];
        foreach (var worker in workers) await worker.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            while (true)
            {
                var status = await Call("ayrport_upload_status", asked);
                if (status.GetProperty("status").GetString() is "Ready" or "Failed") return status;
                await Task.Delay(200, timeout.Token);
            }
        }
        finally
        {
            foreach (var worker in workers)
            {
                await worker.StopAsync(default);
                worker.Dispose();
            }
        }
    }

    private async Task<JsonElement> ReadyAsync(JsonElement saved)
    {
        var status = await CheckedAsync(saved);
        Assert.True(status.GetProperty("status").GetString() == "Ready", status.GetRawText());
        return status;
    }

    private async Task<JsonElement> PublishAsync(JsonElement ready)
    {
        var titleId = ready.GetProperty("titleId").GetGuid();
        var title = (await Call("ayrport_title", new { titleId })).GetProperty("title");
        return await Call("ayrport_publish", new
        {
            titleId, stateToken = title.GetProperty("stateToken").GetString(), releaseId = ready.GetProperty("releaseId").GetGuid(),
            audience = "Public"
        });
    }

    private static string Link(JsonElement saved)
    {
        var upload = saved.GetProperty("upload");
        var key = upload.GetProperty("key").GetString()!;
        Assert.Equal($"{ConnectorApi.Origin}/send#{key}", upload.GetProperty("page").GetString());
        Assert.Equal(ConnectorApi.Origin + "/api/upload-links", upload.GetProperty("address").GetString());
        return key;
    }

    /// <summary>From another site and without a sign-in, as the box in a chat asks.</summary>
    private async Task<HttpResponseMessage> SendAsync(string link, int? index = null, byte[]? file = null)
    {
        using var request = new HttpRequestMessage(file is null ? HttpMethod.Get : HttpMethod.Post,
            "/api/upload-links" + (index is null ? "" : $"/files/{index}"));
        request.Headers.Add("X-Upload-Link", link);
        request.Headers.Add("Origin", "https://box.chat.example");
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        if (file is not null) request.Content = new ByteArrayContent(file);
        var response = await visitor.SendAsync(request);
        Assert.Equal("*", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.DoesNotContain("Set-Cookie", response.Headers.Select(header => header.Key));
        return response;
    }

    private async Task<JsonElement> SentAsync(string link, int index, byte[] file)
    {
        using var response = await SendAsync(link, index, file);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static object ChatFile(string name) => new
    {
        download_url = $"https://files.oaiusercontent.com/{name}?sig=secret", file_id = name, mime_type = "application/octet-stream", file_name = name
    };

    private static byte[] Zip()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("index.html").Open()))
            writer.Write("<!doctype html><title>Tide</title>");
        return stream.ToArray();
    }

    [PostgresFact]
    public async Task A_story_goes_from_scenes_to_its_public_page()
    {
        var saved = await Call("ayrport_save_story", new
        {
            title = "The door", author = "Ada", version = "1.0", scenes = new object[]
            {
                new { id = "door", title = "The door", text = "Rain.\n\nA bell.", svg = Drawing, altText = "A door at night",
                    choices = new[] { new { label = "Go in", next = "hall" }, new { label = "Wait", next = "porch" } } },
                new { id = "hall", title = "The hall", text = "Dust and coats." },
                new { id = "porch", title = "The porch", text = "The rain stops." }
            }
        });
        Assert.Equal("Pending", saved.GetProperty("status").GetString());

        var ready = await ReadyAsync(saved);

        var (titleId, releaseId) = (ready.GetProperty("titleId").GetGuid(), ready.GetProperty("releaseId").GetGuid());
        Assert.Equal($"{ConnectorApi.Origin}/stories/{titleId}/read?preview=true&release={releaseId}", ready.GetProperty("previewUrl").GetString());
        await DbAsync(async db =>
        {
            var story = (await db.Games.AsNoTracking().SingleAsync()).Story!;
            Assert.Equal(("Ada", 1), (story.Author, story.Minutes));
            Assert.Equal("1.0", await db.GameReleases.Select(r => r.Version).SingleAsync());
            Assert.Contains("art/door.svg", await db.ReleaseFiles.Select(f => f.Path).ToListAsync());
        });
        Assert.Equal($"{ConnectorApi.Origin}/stories/{titleId}", (await PublishAsync(ready)).GetProperty("publicUrl").GetString());
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync($"/api/stories/{titleId}")).StatusCode);

        // A new version waits beside the published one, under the title's own name.
        var second = await ReadyAsync(await Call("ayrport_save_story", new { titleId, scenes = new[] { new { title = "Morning", text = "Light." } } }));
        Assert.Contains("published version stays", second.GetProperty("next").GetString());
        await DbAsync(async db =>
        {
            Assert.Equal(releaseId, await db.Games.Select(g => g.ActiveReleaseId).SingleAsync());
            var build = await db.GameReleases.Where(r => r.Id != releaseId).Select(r => r.StorageKey).SingleAsync();
            Assert.Contains("\"title\":\"The door\"", await File.ReadAllTextAsync(
                Directory.GetFiles(Path.Combine(storage.FullName, build), "story.json", SearchOption.AllDirectories).Single()));
        });
    }

    [PostgresFact]
    public async Task A_poem_is_ready_at_once_and_its_next_version_waits_until_it_is_published()
    {
        const string text = "The sea\n   turns.\n\nIt turns again.";
        var ready = await Call("ayrport_save_poem", new
        {
            title = "Sea", description = "A short one", text, excerpt = "The sea", version = "1",
            details = new { author = "Ada", tags = new[] { "shore" }, process = "Written with an assistant" }
        });
        Assert.Equal("Ready", ready.GetProperty("status").GetString());
        var (titleId, releaseId) = (ready.GetProperty("titleId").GetGuid(), ready.GetProperty("releaseId").GetGuid());
        Assert.Equal($"{ConnectorApi.Origin}/poetry/{titleId}?preview=true&releaseId={releaseId}", ready.GetProperty("previewUrl").GetString());
        Assert.Equal($"{ConnectorApi.Origin}/w/team/works/{titleId}", ready.GetProperty("url").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/works/{titleId}")).StatusCode);

        // A draft's newest version is the one that its preview shows. Some assistants send null for what they leave out.
        var better = await Call("ayrport_save_poem", new
        {
            titleId, text = text + "\n", version = "2", title = (string?)null, details = new { author = "Ada", language = (string?)null }
        });
        var title = (await Call("ayrport_title", new { titleId })).GetProperty("title");
        Assert.Equal(better.GetProperty("releaseId").GetGuid(), title.GetProperty("activeReleaseId").GetGuid());
        Assert.True((await PublishAsync(better)).GetProperty("isPublished").GetBoolean());
        async Task<string?> Read() => (await visitor.GetFromJsonAsync<JsonElement>($"/api/works/{titleId}")).GetProperty("edition").GetProperty("text").GetString();
        Assert.Equal(text + "\n", await Read());

        var third = await Call("ayrport_save_poem", new { titleId, text = "The land" });
        Assert.Equal(text + "\n", await Read());
        // An assistant that may only write can't touch what is published. The refusal names the title, so that no second one is made.
        api.Scopes = "ayrport.read ayrport.write";
        Assert.Contains(titleId.ToString(), await ConnectorApi.RefusalAsync(mcp, "ayrport_save_poem", new { titleId, text = "Mine" }));
        api.Scopes = "ayrport.read ayrport.publish";
        await PublishAsync(third);
        Assert.Equal("The land", await Read());
        Assert.Contains("ayrport_save_poem", await Kind());

        async Task<string> Kind()
        {
            api.Scopes = "ayrport.read ayrport.write";
            return await ConnectorApi.RefusalAsync(mcp, "ayrport_save_game", new { titleId, files = new[] { new { path = "index.html", content = "x" } } });
        }
    }

    [PostgresFact]
    public async Task A_graphic_takes_a_drawing_from_the_tool_a_file_from_the_chat_and_one_over_the_link()
    {
        api.Chat = request => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri!.AbsolutePath == "/dunes" ? TestImages.Png(640, 480) : [])
        };
        var saved = await Call("ayrport_save_graphic", new
        {
            title = "Three nights", allowDownload = true, files = new[] { ChatFile("dunes") },
            pictures = new object[]
            {
                new { altText = "Stars", svg = Drawing }, new { altText = "Dunes", caption = "By the sea" }, new { altText = "A lamp" }
            }
        });
        Assert.Equal("Waiting", saved.GetProperty("status").GetString());
        var missing = Assert.Single(saved.GetProperty("missingFiles").EnumerateArray());
        Assert.Equal((2, "picture", "A lamp"), (missing.GetProperty("index").GetInt32(), missing.GetProperty("kind").GetString(), missing.GetProperty("description").GetString()));
        var link = Link(saved);
        Assert.Contains("/api/upload-links/files/2", saved.GetProperty("upload").GetProperty("command").GetString());
        // Only the one who asked for the work gets its link.
        var status = await Call("ayrport_upload_status", new { titleId = saved.GetProperty("titleId").GetGuid(), uploadId = saved.GetProperty("uploadId").GetGuid() });
        Assert.DoesNotContain(link, status.GetRawText());

        using (var shown = await SendAsync(link))
        {
            Assert.True(shown.Headers.CacheControl!.NoStore);
            var work = await shown.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(["endsAt", "files", "kind", "problem", "state", "title"], work.EnumerateObject().Select(field => field.Name).Order());
            Assert.Equal([true, true, false], work.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("received").GetBoolean()));
        }
        using (var wrong = await SendAsync(link, 2, "not a picture"u8.ToArray()))
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrong.StatusCode);
        Assert.Equal("Checking", (await SentAsync(link, 2, TestImages.Jpeg(640, 480))).GetProperty("state").GetString());
        using (var again = await SendAsync(link, 2, TestImages.Jpeg(640, 480))) Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);

        var published = await PublishAsync(await ReadyAsync(saved));

        var titleId = published.GetProperty("id").GetGuid();
        Assert.Equal($"{ConnectorApi.Origin}/graphics/{titleId}", published.GetProperty("publicUrl").GetString());
        var page = await visitor.GetFromJsonAsync<JsonElement>($"/api/works/{titleId}");
        Assert.Equal(["Stars", "Dunes", "A lamp"], page.GetProperty("images").EnumerateArray().Select(image => image.GetProperty("altText").GetString()));
        Assert.Equal(0, await CountAsync(db => db.PendingWorks));
        await DbAsync(async db => Assert.Equal(0, await new GameMediaRepository(db).DiscardAbandonedAsync(DateTimeOffset.UtcNow, default)));
        // Its link opens nothing any more.
        using var ended = await SendAsync(link);
        await TeamPeople.AssertProblemAsync(ended, HttpStatusCode.NotFound, "upload-link-ended");
    }

    [PostgresFact]
    public async Task Replacing_a_work_reclaims_only_its_own_unused_pictures()
    {
        var old = await Call("ayrport_save_graphic", new
        {
            title = "Night", pictures = new object[] { new { altText = "Stars", svg = Drawing }, new { altText = "A lamp" } }
        });
        var titleId = old.GetProperty("titleId").GetGuid();
        await DbAsync(async db => Assert.Equal(0, await new GameMediaRepository(db).DiscardAbandonedAsync(DateTimeOffset.UtcNow, default)));
        await Call("ayrport_save_graphic", new { titleId, pictures = new[] { new { altText = "Dawn" } } });
        await DbAsync(async db =>
        {
            var repository = new GameMediaRepository(db);
            Assert.Equal(1, await repository.DiscardAbandonedAsync(DateTimeOffset.UtcNow, default));
            Assert.Equal(0, await repository.DiscardAbandonedAsync(DateTimeOffset.UtcNow, default));
            Assert.NotNull((await db.GameMedia.AsNoTracking().SingleAsync()).DeletedAt);
        });
    }

    [PostgresFact]
    public async Task Checking_advances_past_a_full_page_even_with_equal_timestamps()
    {
        var work = await Call("ayrport_save_track", new { title = "Night" });
        var title = work.GetProperty("titleId").GetGuid();
        await DbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            for (var i = 0; i < 33; i++)
                db.PendingWorks.Add(new PendingWorkRecord
                {
                    Id = Guid.NewGuid(), GameId = title, CreatedAt = now, State = PendingWorkState.Checking,
                    Subject = ConnectorApi.Subject, LinkHash = Guid.NewGuid().ToString("N"), PlanJson = "{}",
                    LinkEndsAt = now, ExpiresAt = now.AddHours(1)
                });
            await db.SaveChangesAsync();
            var store = new Ayrport.Infrastructure.Works.PendingWorkStore(db);
            var first = await store.CheckingAsync(null, 32);
            Assert.Equal(32, first.Count);
            var last = Assert.Single(await store.CheckingAsync(first[^1], 32));
            Assert.DoesNotContain(last, first);
            Assert.Empty(await store.CheckingAsync(last, 32));
            var waiting = await store.FindAsync(work.GetProperty("uploadId").GetGuid());
            Assert.False(await store.TryAddAsync(waiting! with { Id = Guid.NewGuid() }, "replacement", now));
            Assert.NotNull(await store.FindAsync(waiting!.Id));
        });
    }

    [AudioPublicationTests.AudioFact(database: true)]
    public async Task A_track_takes_its_recording_from_the_chat_and_its_cover_over_the_link()
    {
        api.Chat = _ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(AudioPublicationTests.Tone(7)) };
        var saved = await Call("ayrport_save_track", new
        {
            title = "Harbour", recording = ChatFile("harbour.wav"), coverAltText = "Boats", lyrics = "La la", sampleStartSeconds = 1, sampleSeconds = 5
        });
        Assert.Equal("picture", Assert.Single(saved.GetProperty("missingFiles").EnumerateArray()).GetProperty("kind").GetString());
        await SentAsync(Link(saved), 1, TestImages.Png(600, 600));

        var published = await PublishAsync(await ReadyAsync(saved));

        var titleId = published.GetProperty("id").GetGuid();
        Assert.Equal($"{ConnectorApi.Origin}/music/{titleId}", published.GetProperty("publicUrl").GetString());
        var page = await visitor.GetFromJsonAsync<JsonElement>($"/api/works/{titleId}");
        Assert.Equal("La la", page.GetProperty("edition").GetProperty("lyrics").GetString());
        Assert.Equal(1, await CountAsync(db => db.AudioAssets.Where(audio => audio.Status == "Ready" && audio.ClipBytes > 0)));
    }

    [PostgresFact]
    public async Task A_recording_that_cannot_be_played_says_so()
    {
        var saved = await Call("ayrport_save_track", new { title = "Noise" });
        await SentAsync(Link(saved), 0, [.. AudioPublicationTests.Tone().Take(30)]);

        var failed = await CheckedAsync(saved);

        Assert.Equal("Failed", failed.GetProperty("status").GetString());
        Assert.Contains("couldn't be used", failed.GetProperty("problem").GetString());
    }

    [PostgresFact]
    public async Task A_build_of_a_game_comes_from_the_chat_or_over_the_link()
    {
        api.Chat = _ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip()) };
        var first = await Call("ayrport_save_game", new { title = "Tide", zip = ChatFile("tide.zip"), version = "1.0" });
        Assert.Equal("Pending", first.GetProperty("status").GetString());
        var titleId = (await ReadyAsync(first)).GetProperty("titleId").GetGuid();

        // The chat's file is gone, so the person adds it.
        api.Chat = _ => new(HttpStatusCode.Gone);
        var second = await Call("ayrport_save_game", new { titleId, zip = ChatFile("tide.zip"), version = "1.1" });
        Assert.Contains("couldn't be read from this chat", second.GetProperty("problem").GetString());
        Assert.Equal("Uploaded", (await SentAsync(Link(second), 0, Zip())).GetProperty("state").GetString());
        var ready = await ReadyAsync(second);

        Assert.Equal(titleId, ready.GetProperty("titleId").GetGuid());
        await DbAsync(async db => Assert.Equal(["1.0", "1.1"], await db.GameReleases.Where(r => r.IsValidated).Select(r => r.Version).Order().ToListAsync()));
        Assert.Equal(1, await CountAsync(db => db.Games));
    }

    [PostgresFact]
    public async Task A_link_ends_with_its_hour_with_a_newer_one_and_with_the_persons_rights()
    {
        foreach (var link in new[] { "", "ayrport_send_", "ayrport_send_" + new string('a', 43) })
        {
            using var unknown = await SendAsync(link, 0, [1]);
            await TeamPeople.AssertProblemAsync(unknown, HttpStatusCode.NotFound, "upload-link-ended");
        }

        var first = await Call("ayrport_save_track", new { title = "Song" });
        var titleId = first.GetProperty("titleId").GetGuid();
        var second = Link(await Call("ayrport_save_track", new { titleId }));
        using (var replaced = await SendAsync(Link(first), 0, AudioPublicationTests.Tone())) Assert.Equal(HttpStatusCode.NotFound, replaced.StatusCode);
        using (var outside = await SendAsync(second, 1, [1])) Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);

        api.Memberships.With(ConnectorApi.Team, ConnectorApi.Subject, WorkspaceRole.Viewer);
        using (var refused = await SendAsync(second, 0, AudioPublicationTests.Tone())) Assert.False(refused.IsSuccessStatusCode);
        Assert.Equal(0, await CountAsync(db => db.AudioAssets));
        api.Memberships.With(ConnectorApi.Team, ConnectorApi.Subject, WorkspaceRole.Member);

        await DbAsync(db => db.PendingWorks.ExecuteUpdateAsync(set => set.SetProperty(work => work.LinkEndsAt, DateTimeOffset.UtcNow)));
        using (var ended = await SendAsync(second, 0, AudioPublicationTests.Tone())) Assert.Equal(HttpStatusCode.NotFound, ended.StatusCode);

        // The database keeps a hash of the link.
        await DbAsync(async db => Assert.DoesNotContain(second, await db.PendingWorks.Select(work => work.LinkHash).ToListAsync()));
    }

    [PostgresFact]
    public async Task A_browser_may_send_from_any_site_to_the_link_and_nowhere_else()
    {
        async Task<HttpResponseMessage> Preflight(string path, string method)
        {
            using var request = new HttpRequestMessage(HttpMethod.Options, path);
            request.Headers.Add("Origin", "https://box.chat.example");
            request.Headers.Add("Access-Control-Request-Method", method);
            request.Headers.Add("Access-Control-Request-Headers", "x-upload-link,content-type");
            return await visitor.SendAsync(request);
        }
        using var allowed = await Preflight("/api/upload-links/files/0", "POST");
        Assert.Equal("*", Assert.Single(allowed.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Contains("X-Upload-Link", Assert.Single(allowed.Headers.GetValues("Access-Control-Allow-Headers")));
        Assert.False(allowed.Headers.Contains("Access-Control-Allow-Credentials"));
        foreach (var path in new[] { $"/api/workspaces/{ConnectorApi.Team}/games", "/mcp", "/api/config" })
        {
            using var other = await Preflight(path, "POST");
            Assert.False(other.Headers.Contains("Access-Control-Allow-Origin"));
        }
        using var post = new HttpRequestMessage(HttpMethod.Post, $"/api/workspaces/{ConnectorApi.Team}/games");
        post.Headers.Add("Origin", "https://box.chat.example");
        post.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync(post)).StatusCode);
    }
}
