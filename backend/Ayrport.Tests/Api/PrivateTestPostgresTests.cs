using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ayrport.Api.Delivery;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Startup;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

/// <summary>A saved draft that its editor opens at an address of its own, before it is a version.</summary>
public sealed class PrivateTestPostgresTests
{
    private const string Page = "<h1>Tide</h1>";
    private static readonly byte[] Engine = Encoding.UTF8.GetBytes(new string('W', 16_384));
    private static readonly byte[] Sound = [.. Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7))];

    [PostgresFact]
    public async Task A_player_can_seek_in_the_files_of_a_test_and_load_them_all_at_once()
    {
        await using var studio = await Studio.OpenAsync();
        await using var test = await studio.BeginAsync();

        using var whole = await test.GetAsync("/sound.mp3");
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal(Sound, await whole.Content.ReadAsByteArrayAsync());
        Assert.Equal("audio/mpeg", whole.Content.Headers.ContentType!.MediaType);
        Assert.Equal("bytes", Assert.Single(whole.Headers.AcceptRanges));

        using var part = await test.GetAsync("/sound.mp3", "bytes=1000-1999");
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(Sound[1000..2000], await part.Content.ReadAsByteArrayAsync());
        Assert.Equal("bytes 1000-1999/200000", part.Content.Headers.ContentRange!.ToString());
        using var end = await test.GetAsync("/sound.mp3", "bytes=-10");
        Assert.Equal(Sound[^10..], await end.Content.ReadAsByteArrayAsync());
        using var outside = await test.GetAsync("/sound.mp3", "bytes=200000-");
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, outside.StatusCode);
        using var text = await test.GetAsync("/index.html", "bytes=0-3");
        Assert.Equal("<h1>", await text.Content.ReadAsStringAsync());

        // A page asks for all its pictures and sounds together.
        var many = await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => test.GetAsync("/sound.mp3")));
        Assert.All(many, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
        foreach (var answer in many) answer.Dispose();
    }

    [PostgresFact]
    public async Task A_test_has_the_page_the_session_and_the_rules_of_a_published_work()
    {
        await using var studio = await Studio.OpenAsync();
        await using var test = await studio.BeginAsync();
        await using var version = await studio.LaunchVersionAsync();
        Assert.NotEqual(test.Origin, version.Origin);
        Assert.Matches(@"\Ahttps://t-[0-9a-f]{32}\.games\.example\.test\b", test.Origin);

        async Task<string> Answer(Opened work, string path, string? range = null)
        {
            using var response = await work.GetAsync(path, range);
            var headers = response.Headers.Concat(response.Content.Headers).Select(h => $"{h.Key}: {string.Join(", ", h.Value)}").Order();
            var all = $"{(int)response.StatusCode}\n{string.Join('\n', headers)}\n{await response.Content.ReadAsStringAsync()}";
            // Each refusal has a number of its own for the log.
            return Regex.Replace(all, "\"traceId\":\"[^\"]+\"", "NUMBER");
        }
        foreach (var path in new[] { "/__ayr/any/open", "/__ayr/any/worker.js", "/__ayr/any/close", "/index.html", "/index.html?level=2", "/missing.html", "/ayr.json", "/api/config" })
            Assert.Equal(await Answer(version, path), await Answer(test, path));
        Assert.Equal(await Answer(version, "/index.html", "bytes=1-2"), await Answer(test, "/index.html", "bytes=1-2"));
        Assert.Equal(version.SetCookie.Split("; expires")[0].Split('=')[0], test.SetCookie.Split('=')[0]);
        static string Rules(string cookie) => string.Join(';', cookie.Split(';')[1..].Where(rule => !rule.StartsWith(" expires=")));
        Assert.Equal(Rules(version.SetCookie), Rules(test.SetCookie));

        // The same is said here once, so that both can't lose it together.
        Assert.StartsWith("__Host-ayrport-work=", test.SetCookie);
        foreach (var rule in new[] { "; secure", "; httponly", "; path=/", "; partitioned" })
            Assert.Contains(rule, test.SetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", test.SetCookie, StringComparison.OrdinalIgnoreCase);
        using var page = await test.GetAsync("/index.html");
        Assert.Equal(Page, await page.Content.ReadAsStringAsync());
        string Header(string name) => Assert.Single(page.Headers.TryGetValues(name, out var values) ? values
            : page.Content.Headers.GetValues(name));
        Assert.Contains("default-src 'none'", Header("Content-Security-Policy"));
        Assert.Contains("frame-ancestors 'self' https://app.example.test", Header("Content-Security-Policy"));
        Assert.EndsWith("sandbox " + WorkHeaders.Sandbox, Header("Content-Security-Policy"));
        Assert.Equal(("no-store", "same-origin", "no-referrer", "nosniff"),
            (Header("Cache-Control"), Header("Cross-Origin-Resource-Policy"), Header("Referrer-Policy"), Header("X-Content-Type-Options")));
    }

    [PostgresFact]
    public async Task An_approved_engine_comes_from_where_every_work_has_it()
    {
        await using var studio = await Studio.OpenAsync();
        var sha256 = Studio.EngineSha256;
        async Task<string[]> Missing()
        {
            using var response = await studio.Client.PostAsJsonAsync($"{studio.Files}", new { files = new[] { sha256 } });
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("missing").Deserialize<string[]>()!;
        }
        var without = (await studio.StartedAsync()).Bytes;
        // Nobody has played with it here yet, so it has to be sent, and the draft's own copy plays.
        Assert.Equal([sha256], await Missing());
        using (var stored = await studio.Client.PutAsync($"{studio.Files}/{sha256}", new ByteArrayContent(Engine)))
            Assert.Equal(HttpStatusCode.NoContent, stored.StatusCode);
        await studio.SaveAsync(Studio.List, engine: true);
        await using (var alone = await studio.BeginAsync())
        using (var own = await alone.GetAsync("/index.wasm"))
            Assert.Equal(Engine, await own.Content.ReadAsByteArrayAsync());

        var shared = Path.Combine(studio.Api.Root, "shared", "sha256", sha256);
        Directory.CreateDirectory(Path.GetDirectoryName(shared)!);
        await File.WriteAllBytesAsync(shared, Engine);
        await studio.Api.DbAsync(db => db.WorkDraftFiles.Where(file => file.Sha256 == sha256).ExecuteDeleteAsync());
        Assert.Empty(await Missing());
        await studio.SaveAsync(Studio.List, engine: true);

        var start = await studio.StartedAsync();
        Assert.Equal(without, start.Bytes);
        await using var test = await studio.EnterAsync(start);
        var address = test.Origin.Replace($"t-{test.Id:N}", "shared") + $"/_shared/{sha256}/library.wasm";
        using (var moved = await test.GetAsync("/index.wasm"))
            Assert.Equal((HttpStatusCode.Redirect, address), (moved.StatusCode, moved.Headers.Location!.ToString()));
        // Ayrport's worker is told where it is.
        using (var told = await test.GetAsync("/index.wasm", cookie: "x=y", header: ("Ayrport-Session", test.Cookie.Split('=')[1])))
            Assert.Equal((HttpStatusCode.NoContent, address), (told.StatusCode, Assert.Single(told.Headers.GetValues("Ayrport-At"))));
        using (var part = await test.GetAsync("/index.wasm", "bytes=0-9"))
            Assert.Equal(Engine[..10], await part.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await test.GetAsync("/index.wasm", cookie: "x=y")).StatusCode);

        // The editor gets it compressed, and keeps it.
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{studio.Files}/{sha256}");
        request.Headers.AcceptEncoding.ParseAdd("br");
        using var read = await studio.Client.SendAsync(request);
        Assert.Equal(("br", "attachment"),
            (Assert.Single(read.Content.Headers.ContentEncoding), read.Content.Headers.ContentDisposition!.DispositionType));
        Assert.Contains("immutable", read.Headers.CacheControl!.ToString());
        Assert.True(read.Headers.CacheControl.Private);
        using var plain = new MemoryStream();
        await using (var brotli = new BrotliStream(await read.Content.ReadAsStreamAsync(), CompressionMode.Decompress))
            await brotli.CopyToAsync(plain);
        Assert.Equal(Engine, plain.ToArray());
    }

    [PostgresFact]
    public async Task A_ticket_opens_one_test_once_and_nothing_else_is_at_its_address()
    {
        await using var studio = await Studio.OpenAsync();
        var start = await studio.StartedAsync();
        Assert.Equal((null, false, "index.html", null, null), (start.ReleaseId, start.CanSave, start.Entry, start.Chapter, start.Preview));
        // It plays also before it has a title, a cover or a maker, so a test never has them.
        Assert.Equal("A test", start.Contents.GetProperty("title").GetString());
        await TeamPeople.AssertProblemAsync(await studio.RedeemAsync(start.Origin, new string('a', 64)), HttpStatusCode.NotFound,
            "launch-expired");
        await using var test = await studio.EnterAsync(start);
        await TeamPeople.AssertProblemAsync(await studio.RedeemAsync(start.Origin, Studio.Ticket(start)), HttpStatusCode.NotFound,
            "launch-expired");

        // One test's session is nothing at another's address, nor is its ticket.
        var other = await studio.StartedAsync();
        await TeamPeople.AssertProblemAsync(await studio.RedeemAsync(start.Origin, Studio.Ticket(other)), HttpStatusCode.NotFound,
            "launch-expired");
        await using var second = await studio.EnterAsync(other);
        Assert.Equal(HttpStatusCode.NotFound, (await second.GetAsync("/index.html", cookie: test.Cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/index.html")).StatusCode);

        foreach (var path in new[] { "/", "/ayr.json", "/api/config", "/API/works", "/mcp", "/health", "/index.html/" })
            Assert.Equal((path, HttpStatusCode.NotFound), (path, (await test.GetAsync(path)).StatusCode));
        foreach (var (name, value) in new[]
        {
            ("Sec-Fetch-Dest", "document"), ("Sec-Fetch-Dest", "serviceworker"), ("Sec-Fetch-Dest", "sharedworker"),
            ("Service-Worker", "script")
        })
            Assert.Equal((value, HttpStatusCode.NotFound), (value, (await test.GetAsync("/index.html", header: (name, value))).StatusCode));
        Assert.Equal(HttpStatusCode.OK, (await test.GetAsync("/index.html", header: ("Sec-Fetch-Dest", "iframe"))).StatusCode);
    }

    [PostgresFact]
    public async Task A_test_ends_with_an_edit_its_cancellation_or_its_time_and_leaves_no_record()
    {
        await using var studio = await Studio.OpenAsync();
        async Task Ends(Func<Opened, Task> action)
        {
            await using var test = await studio.BeginAsync();
            Assert.Equal(HttpStatusCode.OK, (await test.GetAsync("/index.html")).StatusCode);
            await action(test);
            Assert.Equal(HttpStatusCode.NotFound, (await test.GetAsync("/index.html")).StatusCode);
        }
        await Ends(_ => studio.SaveAsync(Studio.List.Replace("Tide", "Ebb")));
        await Ends(async test => Assert.Equal(HttpStatusCode.NoContent,
            (await studio.Client.DeleteAsync($"{studio.Builds}/{test.Id}")).StatusCode));
        await Ends(test => studio.Api.DbAsync(db => db.ArtifactTests.Where(run => run.Id == test.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(run => run.ExpiresAt, DateTimeOffset.UtcNow))));
        await Ends(_ => studio.Api.DbAsync(db => db.Works.ExecuteUpdateAsync(set =>
            set.SetProperty(work => work.HiddenAt, DateTimeOffset.UtcNow))));
        await studio.Api.DbAsync(db => db.Works.ExecuteUpdateAsync(set => set.SetProperty(work => work.HiddenAt, (DateTimeOffset?)null)));
        await Ends(_ =>
        {
            studio.Api.Accounts.Join(studio.Api.WorkspaceId, WorkMediaApi.Owner, WorkspaceRole.Viewer);
            return Task.CompletedTask;
        });

        await studio.Api.DbAsync(async db =>
        {
            Assert.False(await db.WorkLaunches.AnyAsync());
            Assert.False(await db.WorkUploads.AnyAsync());
            Assert.Equal(1, await db.WorkReleases.CountAsync());
        });
    }

    [PostgresFact]
    public async Task Only_an_editor_starts_a_test_and_only_of_what_they_saw_and_can_become_a_version()
    {
        await using var studio = await Studio.OpenAsync();
        using var viewer = studio.As(WorkMediaApi.Viewer);
        using var stranger = studio.As(WorkMediaApi.Stranger);
        using var key = studio.Server.ClientFor(await TestKeys.MakeAsync(studio.Client, studio.Api.WorkspaceId, AgentScopes.All));
        foreach (var client in new[] { viewer, stranger, key })
            Assert.Contains((await client.PostAsJsonAsync(studio.Builds, studio.Saved)).StatusCode,
                new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden });
        Assert.False(await studio.Api.DbAsync(db => db.ArtifactTests.AnyAsync()));

        // A colleague can start one too. They can't end somebody else's.
        const string colleague = "test-colleague";
        studio.Api.Accounts.Join(studio.Api.WorkspaceId, colleague, WorkspaceRole.Member);
        using var editor = studio.As(colleague);
        Assert.Equal(HttpStatusCode.OK, (await editor.PostAsJsonAsync(studio.Builds, studio.Saved)).StatusCode);
        await using var test = await studio.BeginAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await editor.DeleteAsync($"{studio.Builds}/{test.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await test.GetAsync("/index.html")).StatusCode);

        async Task<string> Refused(object body, HttpStatusCode status, string code)
        {
            using var response = await studio.Client.PostAsJsonAsync(studio.Builds, body);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal((status, code), (response.StatusCode, problem.GetProperty("code").GetString()));
            return problem.GetProperty("detail").GetString()!;
        }
        await Refused(new { revision = Guid.NewGuid(), releaseRevision = "1" }, HttpStatusCode.Conflict, "draft-conflict");
        await Refused(new { studio.Saved.Revision, releaseRevision = "2" }, HttpStatusCode.Conflict, "draft-conflict");
        await studio.SaveAsync(" ");
        Assert.Contains("isn't ready", await Refused(studio.Saved, HttpStatusCode.BadRequest, "invalid-request"));
        await studio.SaveAsync(Studio.List.Replace("\"index.html\"", "\"start.html\""));
        Assert.Matches(@"start\.html.*LIST-\d+", await Refused(studio.Saved, HttpStatusCode.BadRequest, "invalid-request"));
    }

    [PostgresFact]
    public async Task Says_that_it_is_unavailable_or_too_much_as_the_other_addresses_do()
    {
        await using var studio = await Studio.OpenAsync(files: 2);
        await using var test = await studio.BeginAsync();
        using (var missing = await test.GetAsync("/missing.png")) Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        studio.Api.Accounts.Down = true;
        await TeamPeople.AssertProblemAsync(await test.GetAsync("/index.html"), HttpStatusCode.ServiceUnavailable, "accounts-unavailable");
        studio.Api.Accounts.Down = false;

        // A guess counts too, before the database is asked.
        using var refused = await test.GetAsync("/index.html", cookie: "__Host-ayrport-work=" + new string('a', 64));
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
    }

    private sealed record Draft(Guid Revision, string ReleaseRevision);

    /// <summary>A work that somebody opened, with its session. Whoever asks for its files isn't signed in there.</summary>
    private sealed class Opened(HttpClient visitor, Guid id, string origin, string setCookie) : IAsyncDisposable
    {
        public Guid Id => id;
        public string Origin => origin;
        public string SetCookie => setCookie;
        public string Cookie => setCookie.Split(';')[0];

        public Task<HttpResponseMessage> GetAsync(string path, string? range = null, string? cookie = null,
            (string Name, string Value)? header = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, origin + path);
            request.Headers.Add("Cookie", cookie ?? Cookie);
            if (range is not null) request.Headers.Range = RangeHeaderValue.Parse(range);
            if (header is { } more) request.Headers.Add(more.Name, more.Value);
            return visitor.SendAsync(request);
        }

        public ValueTask DisposeAsync()
        {
            visitor.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A title with a version, and a draft of the next one with the same page.</summary>
    private sealed class Studio(WorkMediaApi api, WebApplicationFactory<Program> server, Guid work) : IAsyncDisposable
    {
        public const string List = """
            {
              "version": "1.1.0", "title": "Tide", "description": "Watch it.", "language": "en",
              "creators": [{ "name": "Mara Example" }], "entry": "index.html"
            }
            """;
        public static readonly string EngineSha256 = Convert.ToHexStringLower(SHA256.HashData(Engine));
        private static readonly string SoundSha256 = Convert.ToHexStringLower(SHA256.HashData(Sound));

        public WorkMediaApi Api => api;
        public WebApplicationFactory<Program> Server => server;
        public HttpClient Client { get; private set; } = null!;
        public Draft Saved { get; private set; } = null!;
        public string Builds => $"{Title}/builds";
        public string Files => $"{Title}/draft/files";
        private string Title => $"/api/workspaces/{api.WorkspaceId}/works/{work}";

        public static async Task<Studio> OpenAsync(int files = 1000)
        {
            var api = await WorkMediaApi.StartAsync(projects: true);
            var work = await api.CreateWorkAsync(WorkAudience.Team, published: false);
            var server = api.KeyServer(new()
            {
                ["Projects:Enabled"] = "true", ["WorkDelivery:Enabled"] = "true", ["WorkDelivery:Scheme"] = "https",
                ["WorkDelivery:RootDomain"] = "games.example.test", ["WorkDelivery:AppOrigin"] = "https://app.example.test",
                ["WorkDelivery:SharedLibraries:0:Name"] = "Engine", ["WorkDelivery:SharedLibraries:0:Kind"] = "wasm",
                ["WorkDelivery:SharedLibraries:0:Sha256"] = EngineSha256
            }).WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.AddSingleton(new SubjectRateLimits(files, 10, TimeSpan.FromHours(1)))));
            var studio = new Studio(api, server, work);
            studio.Client = studio.As(WorkMediaApi.Owner);
            using (var stored = await studio.Client.PutAsync($"{studio.Files}/{SoundSha256}", new ByteArrayContent(Sound)))
                Assert.Equal(HttpStatusCode.NoContent, stored.StatusCode);
            await studio.SaveAsync(List);
            return studio;
        }

        public HttpClient As(string subject) => server.WithWebHostBuilder(builder => builder.UseTestSubject(subject)).CreateClient();

        public async Task SaveAsync(string list, bool engine = false)
        {
            string[] files = engine ? [SoundSha256, EngineSha256] : [SoundSha256];
            using var save = new HttpRequestMessage(HttpMethod.Put, Title + "/draft")
            {
                Content = JsonContent.Create(new
                {
                    content = new
                    {
                        files = (object[])
                        [
                            new { path = "ayr.json", text = list }, new { path = "index.html", text = Page },
                            .. files.Select(sha256 => new { path = sha256 == SoundSha256 ? "sound.mp3" : "index.wasm", sha256 })
                        ]
                    },
                    revision = Saved?.Revision, files
                })
            };
            save.Headers.Add("If-Ayrport-Release-Revision", "1");
            using var saved = await Client.SendAsync(save);
            Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
            Saved = new((await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetGuid(), "1");
        }

        public Task<WorkLaunchDto> StartedAsync() => LaunchedAsync(Builds, Saved);
        public async Task<Opened> BeginAsync() => await EnterAsync(await StartedAsync());

        /// <summary>The title's version, which the same person tries.</summary>
        public async Task<Opened> LaunchVersionAsync()
        {
            var page = Encoding.UTF8.GetBytes(Page);
            var release = (await api.WorkAsync(work)).ActiveReleaseId!.Value;
            await api.DbAsync(db => db.ReleaseFiles.ExecuteUpdateAsync(set => set
                .SetProperty(file => file.Bytes, page.Length)
                .SetProperty(file => file.Sha256, Convert.ToHexStringLower(SHA256.HashData(page)))));
            var path = WorkDeliveryConfig.LocalPath(api.Services, release, "index.html");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, page);
            return await EnterAsync(await LaunchedAsync($"/api/works/{work}/launch", new { test = true }));
        }

        private async Task<WorkLaunchDto> LaunchedAsync(string path, object body)
        {
            using var response = await Client.PostAsJsonAsync(path, body);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<WorkLaunchDto>(WorkMediaApi.Json))!;
        }

        public static string Ticket(WorkLaunchDto launch)
        {
            LaunchedWork.AssertAddress(launch.Origin, launch.Address);
            return launch.Address.Split('#')[1];
        }

        public Task<HttpResponseMessage> RedeemAsync(string origin, string ticket) =>
            Visitor().PostAsJsonAsync(origin + "/__ayr/any/session", new { ticket });

        public async Task<Opened> EnterAsync(WorkLaunchDto launch)
        {
            using var session = await RedeemAsync(launch.Origin, Ticket(launch));
            Assert.Equal(HttpStatusCode.OK, session.StatusCode);
            return new(Visitor(), launch.LaunchId, launch.Origin, Assert.Single(session.Headers.GetValues("Set-Cookie")));
        }

        private HttpClient Visitor() => server.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await server.DisposeAsync();
            await api.DisposeAsync();
        }
    }
}
