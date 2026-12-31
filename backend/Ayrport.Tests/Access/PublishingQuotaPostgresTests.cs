using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime.Downloads;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ayrport.Application.Common;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Ayrport.Application.Gamelets;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Access;

public sealed class PublishingQuotaPostgresTests
{
    [PostgresFact]
    public async Task Catalog_hides_games_at_monthly_cap_and_usage_is_private_to_publishers()
    {
        var fixture = await QuotaFixture.CreateAsync(
            new() { ["games"] = 10, ["monthly_delivery_mb"] = 1, ["retained_bytes_mb"] = 2 });
        await using (fixture)
        {
            var now = DateTimeOffset.UtcNow;
            var gameId = Guid.NewGuid();
            var releaseId = Guid.NewGuid();
            AddGame(fixture.Db, gameId, releaseId, fixture.WorkspaceId, now);
            var game = fixture.Db.Games.Local.Single(g => g.Id == gameId);
            game.Audience = GameAudience.Public;
            game.IsPublished = true;
            game.MetadataRevision = 1;
            AddRelease(fixture.Db, gameId, releaseId, 500 * 1024, now);
            await fixture.Db.SaveChangesAsync();

            var catalog = (await fixture.Client.GetFromJsonAsync<ListPage<GameCard>>("/api/games"))!.Items;
            Assert.Contains(catalog!, item => item.Id == gameId);
            Assert.Equal(HttpStatusCode.OK,
                (await fixture.Client.GetAsync($"/api/games/{gameId}")).StatusCode);

            var month = new DateOnly(now.UtcDateTime.Year, now.UtcDateTime.Month, 1);
            var downloads = TestDownloads.Of(fixture.WorkspaceId, 1024 * 1024, now);
            fixture.Db.Downloads.Add(downloads);
            await fixture.Db.SaveChangesAsync();

            var usageResponse = await fixture.Client.GetAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/usage");
            Assert.Equal(HttpStatusCode.OK, usageResponse.StatusCode);
            using var usage = JsonDocument.Parse(await usageResponse.Content.ReadAsStringAsync());
            Assert.Equal(1, usage.RootElement.GetProperty("games").GetInt32());
            Assert.Equal(1, usage.RootElement.GetProperty("publishedGames").GetInt32());
            Assert.Equal(500 * 1024, usage.RootElement.GetProperty("retainedBytes").GetInt64());
            Assert.Equal(1024 * 1024,
                usage.RootElement.GetProperty("deliveredBytesThisMonth").GetInt64());
            Assert.Equal(1, usage.RootElement.GetProperty("limits")
                .GetProperty("monthly_delivery_mb").GetInt32());
            Assert.Equal("no-store", usageResponse.Headers.CacheControl?.ToString());

            using var files = JsonDocument.Parse(await fixture.Client.GetStringAsync(
                $"/api/workspaces/{fixture.Accounts.Handle("quota-publisher")}/files/usage"));
            Assert.Equal(500 * 1024, files.RootElement.GetProperty("storedBytes").GetInt64());
            Assert.Equal(1024 * 1024, files.RootElement.GetProperty("downloadedBytes").GetInt64());
            Assert.Equal(new DateTimeOffset(month.AddMonths(1), TimeOnly.MinValue, TimeSpan.Zero),
                files.RootElement.GetProperty("downloadsResetAt").GetDateTimeOffset());

            catalog = (await fixture.Client.GetFromJsonAsync<ListPage<GameCard>>("/api/games"))!.Items;
            Assert.DoesNotContain(catalog!, item => item.Id == gameId);
            // Its own people go on to twice the limit.
            Assert.Equal(JsonValueKind.Null, (await fixture.Client.GetFromJsonAsync<JsonElement>($"/api/games/{gameId}"))
                .GetProperty("playReturnsAt").ValueKind);
            downloads.Bytes *= 2;
            await fixture.Db.SaveChangesAsync();
            var page = await fixture.Client.GetFromJsonAsync<JsonElement>($"/api/games/{gameId}");
            Assert.Equal(new DateTimeOffset(month.AddMonths(1), TimeOnly.MinValue, TimeSpan.Zero),
                page.GetProperty("playReturnsAt").GetDateTimeOffset());
            Assert.Equal(HttpStatusCode.TooManyRequests,
                (await fixture.Client.PostAsync($"/api/games/{gameId}/launch", null)).StatusCode);

            fixture.Accounts.Join(fixture.WorkspaceId, "quota-publisher", WorkspaceRole.Viewer);
            Assert.Equal(HttpStatusCode.NotFound,
                (await fixture.Client.GetAsync($"/api/workspaces/{fixture.WorkspaceId}/usage")).StatusCode);
        }
    }

    [PostgresFact]
    public async Task Members_can_open_twice_what_others_can()
    {
        var fixture = await QuotaFixture.CreateAsync();
        await using (fixture)
        {
            var meter = fixture.Scope.ServiceProvider.GetRequiredService<WorkspaceDownloads>();
            Task<bool> Count(string? subject, long bytes) => meter.TryCountAsync(fixture.WorkspaceId, 1, subject, bytes);
            Assert.True(await Count("stranger", 1024 * 1024));
            Assert.False(await Count("stranger", 1));
            Assert.False(await Count(null, 1));
            Assert.True(await Count("quota-publisher", 1024 * 1024));
            Assert.False(await Count("quota-publisher", 1));
        }
    }

    /// <summary>Half a gibibyte: what the plan's limit comes to, or the setting where the plan has none.</summary>
    [PostgresTheory]
    [InlineData(5120, null)]
    [InlineData(null, 512)]
    [InlineData(null, null)]
    public async Task One_visitor_cant_use_up_a_months_downloads(int? planMb, int? shareMb)
    {
        var hasShare = planMb != null || shareMb != null;
        var fixture = await QuotaFixture.CreateAsync(planMb is { } limit ? new() { ["monthly_delivery_mb"] = limit } : []);
        await using (fixture)
        {
            var game = await PlayableGames.SeedAsync(fixture.Db, fixture.WorkspaceId, GameAudience.Public);
            var release = fixture.Db.GameReleases.Local.Single();
            Api.PreviewFixtures.AddPreviews(fixture.Db, release, new("play", ["game"], [], [],
                [new("tide", "challenge", "Tide", 15, "Follow the tide")]));
            await fixture.Db.SaveChangesAsync();
            var studio = new GameletStudioStore(fixture.Db);
            var created = await studio.SaveAsync(new("quota-publisher", fixture.WorkspaceId, game, GameletChange.Create,
                Draft: new("project", release.Id, "tide")), DateTimeOffset.UtcNow, default);
            var slot = Assert.IsType<GameletView>(created.Item);
            var revisionId = Assert.Single(slot.Revisions).Id;
            var published = await studio.SaveAsync(new("quota-publisher", fixture.WorkspaceId, game, GameletChange.Publish,
                slot.Id, StateToken: slot.StateToken, RevisionId: revisionId), DateTimeOffset.UtcNow, default);
            Assert.Equal(GameletResult.Ok, published.Result);
            var launch = $"/api/games/{game}/launch";
            var preview = $"/api/games/{game}/gamelets/{slot.Id}/launch";

            async Task AssertAsync(string? subject, HttpStatusCode status, string? code)
            {
                await using var host = fixture.Factory.WithWebHostBuilder(builder => builder
                    .UseSetting("RateLimits:VisitorDownloadsMb", shareMb?.ToString())
                    .ConfigureTestServices(services => services.Configure<TestAuthentication.TestSubjectOptions>(
                        TestAuthentication.SchemeName, o => o.Subject = subject)));
                using var client = host.CreateClient();
                var shares = host.Services.GetRequiredService<VisitorShares>();
                bool TryDownload(int bytes) =>
                    shares.TryTake(subject is null ? "ip:unknown" : "sub:" + subject, fixture.WorkspaceId, planMb, bytes);
                // They have downloaded half a gibibyte of this workspace.
                Assert.True(TryDownload(512 * 1024 * 1024));
                foreach (var path in new[] { launch, preview })
                {
                    // It refills once an hour.
                    while (hasShare && TryDownload(1024)) { }
                    using var response = path == launch
                        ? await client.PostAsync(path, null)
                        : await client.PostAsJsonAsync(path, new { revisionId });
                    var body = await response.Content.ReadAsStringAsync();
                    Assert.True(status == response.StatusCode, $"{path} for {subject}: {response.StatusCode} {body}");
                    if (code != null)
                        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
                }
            }

            var (status, code) = hasShare
                ? (HttpStatusCode.TooManyRequests, "visitor-download-limit")
                : (HttpStatusCode.OK, null);
            await AssertAsync(null, status, code);
            await AssertAsync("a-player", status, code);
            // The workspace's own people have no share, only the month.
            await AssertAsync("quota-publisher", HttpStatusCode.OK, null);
        }
    }

    private sealed record GameCard(Guid Id);

    [PostgresTheory]
    [InlineData(1)]
    [InlineData(200)]
    [InlineData(400)]
    public async Task Concurrent_drafts_cannot_exceed_the_workspace_game_limit(int limit)
    {
        var fixture = await QuotaFixture.CreateAsync(new() { ["games"] = limit });
        await using (fixture)
        {
            await SeedPublishedAsync(fixture, limit - 1);
            var calls = Enumerable.Range(0, 8).Select(index => fixture.Client.PostAsJsonAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/games",
                new { slug = $"quota-{index}-{Guid.NewGuid():N}", title = "Quota game",
                    description = "Concurrent creation" })).ToArray();
            var results = await Task.WhenAll(calls);
            Assert.Single(results, response => response.StatusCode == HttpStatusCode.Created);
            Assert.All(results, response => Assert.Contains(response.StatusCode,
                new[] { HttpStatusCode.Created, HttpStatusCode.PaymentRequired }));
            Assert.Equal(limit, await fixture.Db.Games.CountAsync(g =>
                g.WorkspaceId == fixture.WorkspaceId));
        }
    }

    [PostgresTheory]
    [InlineData(1)]
    [InlineData(200)]
    [InlineData(400)]
    public async Task Concurrent_publications_return_one_success_and_one_quota_response(int limit)
    {
        var fixture = await QuotaFixture.CreateAsync(
            new() { ["games"] = limit + 1, ["published_games"] = limit });
        await using (fixture)
        {
            // Simulate a workspace with two existing drafts competing for its last publication slot.
            await SeedPublishedAsync(fixture, limit - 1);
            var now = DateTimeOffset.UtcNow;
            var gameOne = Guid.NewGuid();
            var gameTwo = Guid.NewGuid();
            var releaseOne = Guid.NewGuid();
            var releaseTwo = Guid.NewGuid();
            AddGame(fixture.Db, gameOne, releaseOne, fixture.WorkspaceId, now);
            AddGame(fixture.Db, gameTwo, releaseTwo, fixture.WorkspaceId, now);
            AddRelease(fixture.Db, gameOne, releaseOne, 1024, now);
            AddRelease(fixture.Db, gameTwo, releaseTwo, 1024, now);
            await fixture.Db.SaveChangesAsync();

            var responses = await Task.WhenAll(
                fixture.Client.PutAsJsonAsync(
                    $"/api/workspaces/{fixture.WorkspaceId}/games/{gameOne}/publication",
                    PublicationBody.For(fixture.Db.Games.Local.Single(g => g.Id == gameOne))),
                fixture.Client.PutAsJsonAsync(
                    $"/api/workspaces/{fixture.WorkspaceId}/games/{gameTwo}/publication",
                    PublicationBody.For(fixture.Db.Games.Local.Single(g => g.Id == gameTwo))));
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.PaymentRequired);
            // Switching a release changes no slot counts, even for a fully subscribed workspace.
            var published = responses[0].IsSuccessStatusCode ? gameOne : gameTwo;
            var replacement = Guid.NewGuid();
            AddRelease(fixture.Db, published, replacement, 1024, now);
            await fixture.Db.SaveChangesAsync();
            using var switched = await fixture.Client.PutAsJsonAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/games/{published}/active-release",
                new { releaseId = replacement });
            Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
            Assert.Equal(replacement, (await fixture.Db.Games.AsNoTracking().SingleAsync(g => g.Id == published)).ActiveReleaseId);
            Assert.Equal(limit, await fixture.Db.Games.AsNoTracking().CountAsync(g =>
                g.WorkspaceId == fixture.WorkspaceId && g.IsPublished));
        }
    }

    [PostgresFact]
    public async Task Titles_that_went_offline_with_the_plan_return_together_up_to_its_limit()
    {
        var fixture = await QuotaFixture.CreateAsync(new() { ["games"] = 10, ["published_games"] = 2 });
        await using (fixture)
        {
            await SeedPublishedAsync(fixture, 4);
            var games = $"/api/workspaces/{fixture.WorkspaceId}/games";
            // The publisher withdraws one. Then the plan ends, which takes the others offline.
            var withdrawn = (await fixture.Db.Games.AsNoTracking().FirstAsync()).Id;
            using (var response = await fixture.Client.PutAsJsonAsync($"{games}/{withdrawn}/publication", new { published = false }))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await fixture.Db.Games.Where(g => g.IsPublished).ExecuteUpdateAsync(set => set
                .SetProperty(g => g.IsPublished, false).SetProperty(g => g.PublishedAt, DateTimeOffset.UtcNow));

            async Task<int> WaitingAsync()
            {
                var offline = await fixture.Client.GetFromJsonAsync<ListPage<JsonElement>>(games + "?state=Offline");
                Assert.All(offline!.Items, g => Assert.True(g.GetProperty("canReturn").GetBoolean()));
                var usage = await fixture.Client.GetFromJsonAsync<JsonElement>($"/api/workspaces/{fixture.WorkspaceId}/usage");
                Assert.Equal(offline.Items.Count, usage.GetProperty("offlineGames").GetInt32());
                return offline.Items.Count;
            }
            Assert.Equal(3, await WaitingAsync());

            using (var response = await fixture.Client.PostAsync($"{games}/return", null))
                Assert.Equal("""{"restored":2,"offline":1}""", await response.Content.ReadAsStringAsync());
            Assert.Equal(1, await WaitingAsync());
            Assert.Equal(2, await fixture.Db.Games.CountAsync(g => g.IsPublished && g.Id != withdrawn));

            using (var full = await fixture.Client.PostAsync($"{games}/return", null))
                Assert.Equal(HttpStatusCode.PaymentRequired, full.StatusCode);
            fixture.Accounts.Join(fixture.WorkspaceId, "quota-publisher", WorkspaceRole.Viewer);
            using var viewer = await fixture.Client.PostAsync($"{games}/return", null);
            Assert.Equal(HttpStatusCode.NotFound, viewer.StatusCode);
        }
    }

    private static async Task SeedPublishedAsync(QuotaFixture fixture, int count)
    {
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < count; i++)
        {
            var id = Guid.NewGuid();
            var release = Guid.NewGuid();
            AddGame(fixture.Db, id, release, fixture.WorkspaceId, now, published: true);
            AddRelease(fixture.Db, id, release, 1024, now);
        }
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();
    }

    [PostgresFact]
    public async Task Publication_cap_and_retained_bytes_drop_only_after_inactive_release_cleanup()
    {
        var fixture = await QuotaFixture.CreateAsync(
            new() { ["games"] = 10, ["published_games"] = 1, ["retained_bytes_mb"] = 1 });
        await using (fixture)
        {
            var now = DateTimeOffset.UtcNow;
            var gameOne = Guid.NewGuid();
            var gameTwo = Guid.NewGuid();
            var activeOne = Guid.NewGuid();
            var activeTwo = Guid.NewGuid();
            var inactive = Guid.NewGuid();
            AddGame(fixture.Db, gameOne, activeOne, fixture.WorkspaceId, now);
            AddGame(fixture.Db, gameTwo, activeTwo, fixture.WorkspaceId, now);
            AddRelease(fixture.Db, gameOne, activeOne, 100 * 1024, now);
            AddRelease(fixture.Db, gameTwo, activeTwo, 100 * 1024, now);
            AddRelease(fixture.Db, gameOne, inactive, 700 * 1024, now);
            await fixture.Db.SaveChangesAsync();
            var inactiveDirectory = Path.Combine(fixture.Scratch, "releases", inactive.ToString("N"));
            Directory.CreateDirectory(inactiveDirectory);
            await File.WriteAllTextAsync(Path.Combine(inactiveDirectory, "index.html"), "old file");

            var publishOne = await fixture.Client.PutAsJsonAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/games/{gameOne}/publication",
                PublicationBody.For(fixture.Db.Games.Local.Single(g => g.Id == gameOne)));
            Assert.Equal(HttpStatusCode.OK, publishOne.StatusCode);
            var publishTwo = await fixture.Client.PutAsJsonAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/games/{gameTwo}/publication",
                PublicationBody.For(fixture.Db.Games.Local.Single(g => g.Id == gameTwo)));
            Assert.Equal(HttpStatusCode.PaymentRequired, publishTwo.StatusCode);
            Assert.True((await fixture.Db.Games.AsNoTracking().SingleAsync(g => g.Id == gameOne)).IsPublished);
            Assert.False((await fixture.Db.Games.AsNoTracking().SingleAsync(g => g.Id == gameTwo)).IsPublished);

            await RetainedStorageQuota.EnsureFitsAsync(fixture.Db, fixture.WorkspaceId,
                100 * 1024, 1, CancellationToken.None);
            await Assert.ThrowsAsync<RetainedQuotaExceededException>(() =>
                RetainedStorageQuota.EnsureFitsAsync(fixture.Db, fixture.WorkspaceId,
                    200 * 1024, 1, CancellationToken.None));

            var activeDelete = await fixture.Client.DeleteAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/games/{gameOne}/releases/{activeOne}");
            Assert.Equal(HttpStatusCode.Conflict, activeDelete.StatusCode);
            var delete = await fixture.Client.DeleteAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/games/{gameOne}/releases/{inactive}");
            Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
            Assert.False((await fixture.Db.GameReleases.AsNoTracking().SingleAsync(r =>
                r.Id == inactive)).IsValidated);
            await Assert.ThrowsAsync<RetainedQuotaExceededException>(() =>
                RetainedStorageQuota.EnsureFitsAsync(fixture.Db, fixture.WorkspaceId,
                    200 * 1024, 1, CancellationToken.None));

            var cleanup = new ReleaseCleanupWorker(new ReleaseFileCleanup(
                    fixture.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
                    fixture.Factory.Services.GetRequiredService<IOptions<StorageOptions>>(),
                    NullLogger<ReleaseFileCleanup>.Instance),
                NullLogger<ReleaseCleanupWorker>.Instance);
            await cleanup.StartAsync(CancellationToken.None);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (await fixture.Db.ReleaseFiles.AsNoTracking().AnyAsync(f =>
                    f.ReleaseId == inactive, timeout.Token))
                    await Task.Delay(50, timeout.Token);
            }
            finally { await cleanup.StopAsync(CancellationToken.None); }
            Assert.False(Directory.Exists(inactiveDirectory));
            await RetainedStorageQuota.EnsureFitsAsync(fixture.Db, fixture.WorkspaceId,
                800 * 1024, 1, CancellationToken.None);
        }
    }

    [PostgresFact]
    public async Task Studio_pages_with_equal_timestamps_have_stable_non_overlapping_ids()
    {
        await using var fixture = await QuotaFixture.CreateAsync();
        var now = DateTimeOffset.UtcNow;
        var gameIds = Enumerable.Range(0, 23).Select(_ => Guid.NewGuid()).Order().ToArray();
        var releases = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).Order().ToArray();
        foreach (var id in gameIds)
        {
            var active = id == gameIds[0] ? releases[0] : Guid.NewGuid();
            AddGame(fixture.Db, id, active, fixture.WorkspaceId, now);
            AddRelease(fixture.Db, id, active, 2, now);
        }
        foreach (var id in releases.Skip(1))
            AddRelease(fixture.Db, gameIds[0], id, 2, now);
        await fixture.Db.SaveChangesAsync();
        var drafts = new GameDraftStore(fixture.Db, new CatalogOptions(), new(() => false));
        var store = new GameReleaseStore(fixture.Db);
        Assert.Equal(gameIds, (await drafts.ListAsync(fixture.WorkspaceId)).Select(g => g.Id));
        var start = await drafts.PageAsync(fixture.WorkspaceId, new([]), null, null, 20);
        var end = await drafts.PageAsync(fixture.WorkspaceId, new([]), start.NextCursor, null, 20);
        Assert.Equal(20, start.Items.Count);
        Assert.Null(end.NextCursor);
        Assert.Equal(gameIds, start.Items.Concat(end.Items).Select(g => g.Id));
        Assert.Equal((23, 23), (start.Total, end.Total));
        var pages = new List<TitlePage>();
        for (var page = 1; page <= 4; page++)
            pages.Add(await drafts.PageAsync(fixture.WorkspaceId, new([]), null, page, 10));
        Assert.Equal([10, 10, 3, 0], pages.Select(page => page.Items.Count));
        Assert.Equal(gameIds, pages.SelectMany(page => page.Items).Select(g => g.Id));
        Assert.All(pages, page => Assert.Equal((23, null), (page.Total, page.NextCursor)));
        var builds = await store.ListValidatedReleasesAsync(gameIds[0], offset: 0, limit: 9);
        var tail = await store.ListValidatedReleasesAsync(gameIds[0], offset: 8, limit: 9);
        Assert.Equal(9, builds.Count);
        Assert.Equal(releases, builds.Take(8).Concat(tail).Select(r => r.Id));
    }

    [PostgresFact]
    public async Task The_studio_finds_titles_by_name_kind_state_and_audience()
    {
        await using var fixture = await QuotaFixture.CreateAsync();
        var now = DateTimeOffset.UtcNow;
        void Add(string title, Action<GameRecord>? change = null)
        {
            var (id, release) = (Guid.NewGuid(), Guid.NewGuid());
            AddGame(fixture.Db, id, release, fixture.WorkspaceId, now);
            AddRelease(fixture.Db, id, release, 2, now);
            var game = fixture.Db.Games.Local.Single(g => g.Id == id);
            (game.Title, game.Slug, game.Audience) = (title, title.ToLowerInvariant().Replace(' ', '-'), GameAudience.Public);
            change?.Invoke(game);
        }
        Add("Tide 100%");
        Add("Night Tide", g => { g.IsPublished = true; g.PublishedAt = now; });
        // It went offline with the plan. A private one has nowhere to return to.
        Add("Tide Mill", g => g.PublishedAt = now);
        Add("Low Water", g => { g.PublishedAt = now; g.Audience = GameAudience.Private; g.Slug = "tide-is-low"; });
        Add("Flood Tide", g => { g.IsPublished = true; g.HiddenAt = now; });
        await fixture.Db.SaveChangesAsync();
        var drafts = new GameDraftStore(fixture.Db, new CatalogOptions(), new(() => false));
        async Task FindsAsync(TitleFilter filter, params string[] titles) => Assert.Equal(titles.Order(),
            (await drafts.PageAsync(fixture.WorkspaceId, filter, null, 1, null)).Items.Select(g => g.Title).Order());

        await FindsAsync(new(["TIDE"]), "Tide 100%", "Night Tide", "Tide Mill", "Low Water", "Flood Tide");
        await FindsAsync(new(["tide", "night"]), "Night Tide");
        await FindsAsync(new(["0%"]), "Tide 100%");
        await FindsAsync(new(["_"]));
        await FindsAsync(new(["100%"], Kind: PublicationKinds.Game), "Tide 100%");
        await FindsAsync(new([], Audience: GameAudience.Private), "Low Water");
        await FindsAsync(new([], State: TitleState.Draft), "Tide 100%", "Low Water");
        await FindsAsync(new([], State: TitleState.Published), "Night Tide");
        await FindsAsync(new([], State: TitleState.Offline), "Tide Mill");
        await FindsAsync(new([], State: TitleState.Hidden), "Flood Tide");
        await FindsAsync(new(["tide"], "game", TitleState.Published, GameAudience.Public), "Night Tide");
        await FindsAsync(new(["tide"], PublicationKinds.Game, TitleState.Published, GameAudience.Private));

        var games = $"/api/workspaces/{fixture.WorkspaceId}/games";
        var found = await fixture.Client.GetFromJsonAsync<JsonElement>(
            games + "?q=tide&kind=game&state=Published&audience=Public&page=1&limit=1");
        Assert.Equal("Night Tide", Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("title").GetString());
        // The total includes every match across pages.
        var second = await fixture.Client.GetFromJsonAsync<JsonElement>(games + "?q=tide&page=2&limit=2");
        Assert.Equal((2, 5), (second.GetProperty("items").GetArrayLength(), second.GetProperty("total").GetInt32()));
        foreach (var wrong in new[] { "state=Live", "audience=0", "kind=film", "cursor=x", "page=0", "page=x" })
            Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.GetAsync($"{games}?{wrong}")).StatusCode);
    }

    private static void AddGame(AyrportDbContext db, Guid id, Guid activeRelease,
        string workspaceId, DateTimeOffset now, bool published = false) => db.Games.Add(new GameRecord
        {
            Id = id, WorkspaceId = workspaceId, Kind = PublicationKinds.Game, Slug = "quota-" + id.ToString("N"),
            Title = "Quota game", Description = "Test", Audience = GameAudience.Team,
            IsPublished = published, ActiveReleaseId = activeRelease,
            CreatedAt = now, UpdatedAt = now
        });

    private static void AddRelease(AyrportDbContext db, Guid gameId, Guid releaseId,
        long bytes, DateTimeOffset now)
    {
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = releaseId, GameId = gameId, Sha256 = new string('a', 64),
            StorageKey = "releases/" + releaseId.ToString("N"), IsValidated = true,
            ArtifactJson = new ArtifactProfile("play", ["game"], [], [], []).ToJson(),
            CreatedAt = now, ValidatedAt = now
        });
        db.ReleaseFiles.Add(new ReleaseFileRecord
        {
            ReleaseId = releaseId, Path = "index.html", Bytes = bytes,
            Sha256 = new string('b', 64)
        });
    }

    private sealed class QuotaFixture : IAsyncDisposable
    {
        public required WebApplicationFactory<Program> Factory { get; init; }
        public required TestAccounts Accounts { get; init; }
        public required HttpClient Client { get; init; }
        public required IServiceScope Scope { get; init; }
        public required AyrportDbContext Db { get; init; }
        public required string WorkspaceId { get; init; }
        public required string Scratch { get; init; }

        public static async Task<QuotaFixture> CreateAsync(Dictionary<string, int?>? limits = null)
        {
            var connection = PostgresFactAttribute.ServerConnectionString;
            await using (var migration = new AyrportDbContext(
                new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(connection).Options))
                await migration.Database.MigrateAsync();
            var scratch = Path.Combine(Path.GetTempPath(), "ayrport-quota-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            var accounts = new TestAccounts();
            var workspaceId = accounts.Personal("quota-publisher");
            accounts.Publish(workspaceId, limits: limits);
            var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseTestAccounts(accounts);
                builder.UseTestSubject("quota-publisher");
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Database"] = connection,
                        ["Database:Migrate"] = "skip",
                        ["Storage:Mode"] = "local",
                        ["Storage:Root"] = scratch,
                        ["Processing:Mode"] = "disabled",
                        ["GameDelivery:Enabled"] = "true",
                        ["GameDelivery:RootDomain"] = "games.localhost",
                        ["GameDelivery:Scheme"] = "http",
                        ["GameDelivery:Port"] = "80",
                        ["GameDelivery:AppOrigin"] = "http://localhost"
                    }));
                builder.ConfigureServices(services => services.AddSingleton<StoragePaths>());
            });
            var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false, HandleCookies = false
            });
            var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            Assert.Equal(new Npgsql.NpgsqlConnectionStringBuilder(connection).Database,
                db.Database.GetDbConnection().Database);
            await db.KnowAsync(workspaceId);
            return new QuotaFixture
            {
                Factory = factory, Accounts = accounts, Client = client, Scope = scope, Db = db,
                WorkspaceId = workspaceId, Scratch = scratch
            };
        }

        public async ValueTask DisposeAsync()
        {
            Db.ChangeTracker.Clear();
            await Db.Games.Where(g => g.WorkspaceId == WorkspaceId).ExecuteDeleteAsync();
            await Db.Downloads.Where(u => u.WorkspaceId == WorkspaceId).ExecuteDeleteAsync();
            Scope.Dispose();
            Client.Dispose();
            Factory.Dispose();
            Directory.Delete(Scratch, recursive: true);
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

}
