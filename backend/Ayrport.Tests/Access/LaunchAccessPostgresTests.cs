using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Access;

/// <summary>Hiding a title applies to launches, unused tickets and sessions already serving work files.</summary>
public sealed class HiddenTitleDeliveryPostgresTests
{
    private const string Html = "<html>game</html>";

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Hiding_a_title_stops_play_and_creator_previews_even_after_launch(bool preview)
    {
        await using var fixture = await Fixture.CreateAsync();
        var host = fixture.Host(preview ? "publisher" : "player");
        using var user = Client(host);
        var launch = $"/api/works/{fixture.WorkId}/launch";

        var (openHost, openTicket) = await fixture.LaunchAsync(user, preview);
        var (unusedHost, unusedTicket) = await fixture.LaunchAsync(user, preview);
        var cookie = await RedeemAsync(user, openHost, openTicket);
        Assert.Equal(Html, await (await FileAsync(user, openHost, cookie)).Content.ReadAsStringAsync());

        await host.Services.DecideAsync("title", fixture.WorkId, hidden: true);
        Assert.Equal(HttpStatusCode.NotFound, (await FileAsync(user, openHost, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Redeem(user, unusedHost, unusedTicket)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.PostAsync(launch + (preview ? "?preview=true" : ""), null)).StatusCode);

        await host.Services.DecideAsync("title", fixture.WorkId, hidden: false);
        // Play and private previews are back as they were.
        await fixture.LaunchAsync(user, preview);
    }

    [PostgresFact]
    public async Task A_first_version_is_previewed_by_its_editor_before_it_is_active_and_by_nobody_else()
    {
        await using var fixture = await Fixture.CreateAsync();
        var release = await fixture.DeactivateAsync();
        using var editor = Client(fixture.Host("publisher"));
        using var player = Client(fixture.Host("player"));
        var work = $"/api/works/{fixture.WorkId}";

        Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync(work + "?preview=true")).StatusCode);
        var (host, ticket) = await fixture.LaunchAsync(editor, preview: true, release);
        var cookie = await RedeemAsync(editor, host, ticket);
        Assert.Equal(Html, await (await FileAsync(editor, host, cookie)).Content.ReadAsStringAsync());

        // Without a version in the link there is nothing to open, and no player has anything yet.
        Assert.Equal(HttpStatusCode.NotFound, (await editor.PostAsync(work + "/launch?preview=true", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync(work)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await player.PostAsync($"{work}/launch?preview=true&release={release}", null)).StatusCode);
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    private static async Task<string> RedeemAsync(HttpClient client, string host, string ticket)
    {
        var response = await Redeem(client, host, ticket);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
    }

    private static Task<HttpResponseMessage> Redeem(HttpClient client, string host, string ticket)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/__session") { Content = JsonContent.Create(new { ticket }) };
        request.Headers.Host = host;
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> FileAsync(HttpClient client, string host, string cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/index.html");
        request.Headers.Host = host;
        request.Headers.TryAddWithoutValidation("Cookie", cookie);
        return client.SendAsync(request);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly List<WebApplicationFactory<Program>> hosts = [];
        public required string Connection { get; init; }
        public required string Root { get; init; }
        public required string WorkspaceId { get; init; }
        public required TestAccounts Accounts { get; init; }
        public required Guid WorkId { get; init; }

        public static async Task<Fixture> CreateAsync()
        {
            var connection = PostgresFactAttribute.ServerConnectionString;
            await using var db = new AyrportDbContext(
                new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(connection).Options);
            await db.Database.MigrateAsync();
            var root = Path.Combine(Path.GetTempPath(), "ayrport-hidden-" + Guid.NewGuid().ToString("N"));
            var accounts = new TestAccounts();
            var workspaceId = accounts.Personal("publisher");
            accounts.Publish(workspaceId);
            await db.KnowAsync(workspaceId);
            var workId = Guid.NewGuid();
            var activeId = Guid.NewGuid();
            Directory.CreateDirectory(Path.Combine(root, "releases", activeId.ToString("N")));
            await File.WriteAllTextAsync(Path.Combine(root, "releases", activeId.ToString("N"), "index.html"), Html);
            var now = DateTimeOffset.UtcNow;
            db.Works.Add(new WorkRecord
            {
                Id = workId, WorkspaceId = workspaceId, Slug = "recheck-" + workId.ToString("N"),
                Title = "Hidden", Description = "Test", Audience = WorkAudience.Public,
                IsPublished = true, ActiveReleaseId = activeId, MetadataRevision = 1, CreatedAt = now, UpdatedAt = now
            });
            db.WorkReleases.Add(new WorkReleaseRecord
            {
                ArtifactJson = Ayrport.Application.Works.ArtifactOutput.DefaultManifest,
                Id = activeId, WorkId = workId, Sha256 = new string('a', 64), StorageKey = "releases/game",
                IsValidated = true, CreatedAt = now, ValidatedAt = now
            });
            db.ReleaseFiles.Add(new ReleaseFileRecord
            {
                ReleaseId = activeId, Path = "index.html", Bytes = Encoding.UTF8.GetByteCount(Html),
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Html)))
            });
            await db.SaveChangesAsync();
            return new Fixture
            {
                Connection = connection, Root = root, Accounts = accounts, WorkspaceId = workspaceId, WorkId = workId
            };
        }

        /// <summary>An API host signed in as <paramref name="subject"/>.</summary>
        public WebApplicationFactory<Program> Host(string subject)
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Database"] = Connection,
                ["Storage:Mode"] = "local",
                ["Storage:Root"] = Root,
                ["Processing:Mode"] = "disabled",
                ["WorkDelivery:RootDomain"] = "games.localhost",
                ["WorkDelivery:Enabled"] = "true",
                ["WorkDelivery:Scheme"] = "http",
                ["WorkDelivery:AppOrigin"] = "http://localhost"
            };
            var host = new AyrportApiFactory(settings, configure: builder => builder
                .UseTestSubject(subject)
                .ConfigureTestServices(services => services.AddSingleton<StoragePaths>())) { Accounts = Accounts };
            hosts.Add(host);
            return host;
        }

        /// <summary>Makes the title a draft with a version that nobody chose yet, and returns that version.</summary>
        public async Task<Guid> DeactivateAsync()
        {
            await using var db = new AyrportDbContext(
                new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(Connection).Options);
            var work = await db.Works.SingleAsync(g => g.Id == WorkId);
            var release = work.ActiveReleaseId!.Value;
            work.ActiveReleaseId = null;
            work.IsPublished = false;
            await db.SaveChangesAsync();
            return release;
        }

        public async Task<(string Host, string Ticket)> LaunchAsync(HttpClient user, bool preview, Guid? release = null)
        {
            var response = await user.PostAsync($"/api/works/{WorkId}/launch" + (preview ? "?preview=true" : "") +
                (release is { } id ? $"&release={id}" : ""), null);
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return (new Uri(body.RootElement.GetProperty("contentOrigin").GetString()!).Host,
                body.RootElement.GetProperty("embedUrl").GetString()!.Split("#ticket=", 2)[1]);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var host in hosts)
                await host.DisposeAsync();
            await using var db = new AyrportDbContext(
                new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(Connection).Options);
            await db.Works.Where(g => g.Id == WorkId).ExecuteDeleteAsync();
            Directory.Delete(Root, recursive: true);
        }
    }
}
