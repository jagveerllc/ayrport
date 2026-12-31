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
using Ayrport.Application.Previews;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Access;

public sealed class PublishingQuotaPostgresTests
{
    [PostgresFact]
    public async Task Catalog_hides_works_at_monthly_cap_and_usage_is_private_to_publishers()
    {
        var fixture = await QuotaFixture.CreateAsync(
            new() { ["games"] = 10, ["monthly_delivery_mb"] = 1, ["retained_bytes_mb"] = 2 });
        await using (fixture)
        {
            var now = DateTimeOffset.UtcNow;
            var workId = Guid.NewGuid();
            var releaseId = Guid.NewGuid();
            AddWork(fixture.Db, workId, releaseId, fixture.WorkspaceId, now);
            var work = fixture.Db.Works.Local.Single(g => g.Id == workId);
            work.Audience = WorkAudience.Public;
            work.IsPublished = true;
            work.MetadataRevision = 1;
            AddRelease(fixture.Db, workId, releaseId, 500 * 1024, now);
            await fixture.Db.SaveChangesAsync();

            var catalog = (await fixture.Client.GetFromJsonAsync<ListPage<WorkCard>>("/api/works"))!.Items;
            Assert.Contains(catalog!, item => item.Id == workId);
            Assert.Equal(HttpStatusCode.OK,
                (await fixture.Client.GetAsync($"/api/works/{workId}")).StatusCode);

            var month = new DateOnly(now.UtcDateTime.Year, now.UtcDateTime.Month, 1);
            var downloads = TestDownloads.Of(fixture.WorkspaceId, 1024 * 1024, now);
            fixture.Db.Downloads.Add(downloads);
            await fixture.Db.SaveChangesAsync();

            var usageResponse = await fixture.Client.GetAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/usage");
            Assert.Equal(HttpStatusCode.OK, usageResponse.StatusCode);
            using var usage = JsonDocument.Parse(await usageResponse.Content.ReadAsStringAsync());
            Assert.Equal(1, usage.RootElement.GetProperty("works").GetInt32());
            Assert.Equal(1, usage.RootElement.GetProperty("publishedWorks").GetInt32());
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

            catalog = (await fixture.Client.GetFromJsonAsync<ListPage<WorkCard>>("/api/works"))!.Items;
            Assert.DoesNotContain(catalog!, item => item.Id == workId);
            // Its own people go on to twice the limit.
            Assert.Equal(JsonValueKind.Null, (await fixture.Client.GetFromJsonAsync<JsonElement>($"/api/works/{workId}"))
                .GetProperty("playReturnsAt").ValueKind);
            downloads.Bytes *= 2;
            await fixture.Db.SaveChangesAsync();
            var page = await fixture.Client.GetFromJsonAsync<JsonElement>($"/api/works/{workId}");
            Assert.Equal(new DateTimeOffset(month.AddMonths(1), TimeOnly.MinValue, TimeSpan.Zero),
                page.GetProperty("playReturnsAt").GetDateTimeOffset());
            Assert.Equal(HttpStatusCode.TooManyRequests,
                (await fixture.Client.PostAsync($"/api/works/{workId}/launch", null)).StatusCode);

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
            var work = await PlayableWorks.SeedAsync(fixture.Db, fixture.WorkspaceId, WorkAudience.Public);
            var release = fixture.Db.WorkReleases.Local.Single();
            PreviewFixtures.AddPreviews(fixture.Db, release, new("play", ["game"], [], [],
                [new("tide", "challenge", "Tide", 15, "Follow the tide")]));
            await fixture.Db.SaveChangesAsync();
            var studio = new PreviewStudioStore(fixture.Db);
            var created = await studio.SaveAsync(new("quota-publisher", fixture.WorkspaceId, work, PreviewChange.Create,
                Draft: new("project", release.Id, "tide")), DateTimeOffset.UtcNow, default);
            var slot = Assert.IsType<PreviewView>(created.Item);
            var revisionId = Assert.Single(slot.Revisions).Id;
            var published = await studio.SaveAsync(new("quota-publisher", fixture.WorkspaceId, work, PreviewChange.Publish,
                slot.Id, StateToken: slot.StateToken, RevisionId: revisionId), DateTimeOffset.UtcNow, default);
            Assert.Equal(PreviewResult.Ok, published.Result);
            var launch = $"/api/works/{work}/launch";
            var preview = $"/api/works/{work}/previews/{slot.Id}/launch";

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

    private sealed record WorkCard(Guid Id);

    [PostgresTheory]
    [InlineData(1)]
    [InlineData(200)]
    [InlineData(400)]
    public async Task Concurrent_drafts_cannot_exceed_the_workspace_work_limit(int limit)
    {
        var fixture = await QuotaFixture.CreateAsync(new() { ["games"] = limit });
        await using (fixture)
        {
            await SeedPublishedAsync(fixture, limit - 1);
            var calls = Enumerable.Range(0, 8).Select(index => fixture.Client.PostAsJsonAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/works",
                new { slug = $"quota-{index}-{Guid.NewGuid():N}", title = "Quota game",
                    description = "Concurrent creation" })).ToArray();
            var results = await Task.WhenAll(calls);
            Assert.Single(results, response => response.StatusCode == HttpStatusCode.Created);
            Assert.All(results, response => Assert.Contains(response.StatusCode,
                new[] { HttpStatusCode.Created, HttpStatusCode.PaymentRequired }));
            Assert.Equal(limit, await fixture.Db.Works.CountAsync(g =>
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
            var workOne = Guid.NewGuid();
            var workTwo = Guid.NewGuid();
            var releaseOne = Guid.NewGuid();
            var releaseTwo = Guid.NewGuid();
            AddWork(fixture.Db, workOne, releaseOne, fixture.WorkspaceId, now);
            AddWork(fixture.Db, workTwo, releaseTwo, fixture.WorkspaceId, now);
            AddRelease(fixture.Db, workOne, releaseOne, 1024, now);
            AddRelease(fixture.Db, workTwo, releaseTwo, 1024, now);
            await fixture.Db.SaveChangesAsync();

            var responses = await Task.WhenAll(
                fixture.Client.PutAsJsonAsync(
                    $"/api/workspaces/{fixture.WorkspaceId}/works/{workOne}/publication",
                    PublicationBody.For(fixture.Db.Works.Local.Single(g => g.Id == workOne))),
                fixture.Client.PutAsJsonAsync(
                    $"/api/workspaces/{fixture.WorkspaceId}/works/{workTwo}/publication",
                    PublicationBody.For(fixture.Db.Works.Local.Single(g => g.Id == workTwo))));
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.PaymentRequired);
            // Switching a release changes no slot counts, even for a fully subscribed workspace.
            var published = responses[0].IsSuccessStatusCode ? workOne : workTwo;
            var replacement = Guid.NewGuid();
            AddRelease(fixture.Db, published, replacement, 1024, now);
            await fixture.Db.SaveChangesAsync();
            using var switched = await fixture.Client.PutAsJsonAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/works/{published}/active-release",
                new { releaseId = replacement });
            Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
            Assert.Equal(replacement, (await fixture.Db.Works.AsNoTracking().SingleAsync(g => g.Id == published)).ActiveReleaseId);
            Assert.Equal(limit, await fixture.Db.Works.AsNoTracking().CountAsync(g =>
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
            var works = $"/api/workspaces/{fixture.WorkspaceId}/works";
            // The publisher withdraws one. Then the plan ends, which takes the others offline.
            var withdrawn = (await fixture.Db.Works.AsNoTracking().FirstAsync()).Id;
            using (var response = await fixture.Client.PutAsJsonAsync($"{works}/{withdrawn}/publication", new { published = false }))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await fixture.Db.Works.Where(g => g.IsPublished).ExecuteUpdateAsync(set => set
                .SetProperty(g => g.IsPublished, false).SetProperty(g => g.PublishedAt, DateTimeOffset.UtcNow));

            async Task<int> WaitingAsync()
            {
                var offline = await fixture.Client.GetFromJsonAsync<ListPage<JsonElement>>(works + "?state=Offline");
                Assert.All(offline!.Items, g => Assert.True(g.GetProperty("canReturn").GetBoolean()));
                var usage = await fixture.Client.GetFromJsonAsync<JsonElement>($"/api/workspaces/{fixture.WorkspaceId}/usage");
                Assert.Equal(offline.Items.Count, usage.GetProperty("offlineWorks").GetInt32());
                return offline.Items.Count;
            }
            Assert.Equal(3, await WaitingAsync());

            using (var response = await fixture.Client.PostAsync($"{works}/return", null))
                Assert.Equal("""{"restored":2,"offline":1}""", await response.Content.ReadAsStringAsync());
            Assert.Equal(1, await WaitingAsync());
            Assert.Equal(2, await fixture.Db.Works.CountAsync(g => g.IsPublished && g.Id != withdrawn));

            using (var full = await fixture.Client.PostAsync($"{works}/return", null))
                Assert.Equal(HttpStatusCode.PaymentRequired, full.StatusCode);
            fixture.Accounts.Join(fixture.WorkspaceId, "quota-publisher", WorkspaceRole.Viewer);
            using var viewer = await fixture.Client.PostAsync($"{works}/return", null);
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
            AddWork(fixture.Db, id, release, fixture.WorkspaceId, now, published: true);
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
            var workOne = Guid.NewGuid();
            var workTwo = Guid.NewGuid();
            var activeOne = Guid.NewGuid();
            var activeTwo = Guid.NewGuid();
            var inactive = Guid.NewGuid();
            AddWork(fixture.Db, workOne, activeOne, fixture.WorkspaceId, now);
            AddWork(fixture.Db, workTwo, activeTwo, fixture.WorkspaceId, now);
            AddRelease(fixture.Db, workOne, activeOne, 100 * 1024, now);
            AddRelease(fixture.Db, workTwo, activeTwo, 100 * 1024, now);
            AddRelease(fixture.Db, workOne, inactive, 700 * 1024, now);
            await fixture.Db.SaveChangesAsync();
            var inactiveDirectory = Path.Combine(fixture.Scratch, "releases", inactive.ToString("N"));
            Directory.CreateDirectory(inactiveDirectory);
            await File.WriteAllTextAsync(Path.Combine(inactiveDirectory, "index.html"), "old file");

            var publishOne = await fixture.Client.PutAsJsonAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/works/{workOne}/publication",
                PublicationBody.For(fixture.Db.Works.Local.Single(g => g.Id == workOne)));
            Assert.Equal(HttpStatusCode.OK, publishOne.StatusCode);
            var publishTwo = await fixture.Client.PutAsJsonAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/works/{workTwo}/publication",
                PublicationBody.For(fixture.Db.Works.Local.Single(g => g.Id == workTwo)));
            Assert.Equal(HttpStatusCode.PaymentRequired, publishTwo.StatusCode);
            Assert.True((await fixture.Db.Works.AsNoTracking().SingleAsync(g => g.Id == workOne)).IsPublished);
            Assert.False((await fixture.Db.Works.AsNoTracking().SingleAsync(g => g.Id == workTwo)).IsPublished);

            await RetainedStorageQuota.EnsureFitsAsync(fixture.Db, fixture.WorkspaceId,
                100 * 1024, 1, CancellationToken.None);
            await Assert.ThrowsAsync<RetainedQuotaExceededException>(() =>
                RetainedStorageQuota.EnsureFitsAsync(fixture.Db, fixture.WorkspaceId,
                    200 * 1024, 1, CancellationToken.None));

            var activeDelete = await fixture.Client.DeleteAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/works/{workOne}/releases/{activeOne}");
            Assert.Equal(HttpStatusCode.Conflict, activeDelete.StatusCode);
            var delete = await fixture.Client.DeleteAsync(
                $"/api/workspaces/{fixture.WorkspaceId}/works/{workOne}/releases/{inactive}");
            Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
            Assert.False((await fixture.Db.WorkReleases.AsNoTracking().SingleAsync(r =>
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
        var workIds = Enumerable.Range(0, 23).Select(_ => Guid.NewGuid()).Order().ToArray();
        var releases = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).Order().ToArray();
        foreach (var id in workIds)
        {
            var active = id == workIds[0] ? releases[0] : Guid.NewGuid();
            AddWork(fixture.Db, id, active, fixture.WorkspaceId, now);
            AddRelease(fixture.Db, id, active, 2, now);
        }
        foreach (var id in releases.Skip(1))
            AddRelease(fixture.Db, workIds[0], id, 2, now);
        await fixture.Db.SaveChangesAsync();
        var drafts = new NewWorkStore(fixture.Db, new CatalogOptions(), new(() => false));
        var store = new WorkReleaseStore(fixture.Db);
        Assert.Equal(workIds, (await drafts.ListAsync(fixture.WorkspaceId)).Select(g => g.Id));
        var start = await drafts.PageAsync(fixture.WorkspaceId, new([]), null, null, 20);
        var end = await drafts.PageAsync(fixture.WorkspaceId, new([]), start.NextCursor, null, 20);
        Assert.Equal(20, start.Items.Count);
        Assert.Null(end.NextCursor);
        Assert.Equal(workIds, start.Items.Concat(end.Items).Select(g => g.Id));
        Assert.Equal((23, 23), (start.Total, end.Total));
        var pages = new List<TitlePage>();
        for (var page = 1; page <= 4; page++)
            pages.Add(await drafts.PageAsync(fixture.WorkspaceId, new([]), null, page, 10));
        Assert.Equal([10, 10, 3, 0], pages.Select(page => page.Items.Count));
        Assert.Equal(workIds, pages.SelectMany(page => page.Items).Select(g => g.Id));
        Assert.All(pages, page => Assert.Equal((23, null), (page.Total, page.NextCursor)));
        var builds = await store.ListValidatedReleasesAsync(workIds[0], offset: 0, limit: 9);
        var tail = await store.ListValidatedReleasesAsync(workIds[0], offset: 8, limit: 9);
        Assert.Equal(9, builds.Count);
        Assert.Equal(releases, builds.Take(8).Concat(tail).Select(r => r.Id));
    }

    [PostgresFact]
    public async Task The_studio_finds_titles_by_name_kind_state_and_audience()
    {
        await using var fixture = await QuotaFixture.CreateAsync();
        var now = DateTimeOffset.UtcNow;
        void Add(string title, Action<WorkRecord>? change = null)
        {
            var (id, release) = (Guid.NewGuid(), Guid.NewGuid());
            AddWork(fixture.Db, id, release, fixture.WorkspaceId, now);
            AddRelease(fixture.Db, id, release, 2, now);
            var work = fixture.Db.Works.Local.Single(g => g.Id == id);
            (work.Title, work.Slug, work.Audience) = (title, title.ToLowerInvariant().Replace(' ', '-'), WorkAudience.Public);
            change?.Invoke(work);
        }
        Add("Tide 100%");
        Add("Night Tide", g => { g.IsPublished = true; g.PublishedAt = now; });
        // It went offline with the plan. A private one has nowhere to return to.
        Add("Tide Mill", g => g.PublishedAt = now);
        Add("Low Water", g => { g.PublishedAt = now; g.Audience = WorkAudience.Private; g.Slug = "tide-is-low"; });
        Add("Flood Tide", g => { g.IsPublished = true; g.HiddenAt = now; });
        await fixture.Db.SaveChangesAsync();
        var drafts = new NewWorkStore(fixture.Db, new CatalogOptions(), new(() => false));
        async Task FindsAsync(TitleFilter filter, params string[] titles) => Assert.Equal(titles.Order(),
            (await drafts.PageAsync(fixture.WorkspaceId, filter, null, 1, null)).Items.Select(g => g.Title).Order());

        await FindsAsync(new(["TIDE"]), "Tide 100%", "Night Tide", "Tide Mill", "Low Water", "Flood Tide");
        await FindsAsync(new(["tide", "night"]), "Night Tide");
        await FindsAsync(new(["0%"]), "Tide 100%");
        await FindsAsync(new(["_"]));
        await FindsAsync(new(["100%"]), "Tide 100%");
        await FindsAsync(new([], Audience: WorkAudience.Private), "Low Water");
        await FindsAsync(new([], State: TitleState.Draft), "Tide 100%", "Low Water");
        await FindsAsync(new([], State: TitleState.Published), "Night Tide");
        await FindsAsync(new([], State: TitleState.Offline), "Tide Mill");
        await FindsAsync(new([], State: TitleState.Hidden), "Flood Tide");
        await FindsAsync(new(["tide"], TitleState.Published, WorkAudience.Public), "Night Tide");
        await FindsAsync(new(["tide"], TitleState.Published, WorkAudience.Private));

        var works = $"/api/workspaces/{fixture.WorkspaceId}/works";
        var found = await fixture.Client.GetFromJsonAsync<JsonElement>(
            works + "?q=tide&state=Published&audience=Public&page=1&limit=1");
        Assert.Equal("Night Tide", Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("title").GetString());
        // The total includes every match across pages.
        var second = await fixture.Client.GetFromJsonAsync<JsonElement>(works + "?q=tide&page=2&limit=2");
        Assert.Equal((2, 5), (second.GetProperty("items").GetArrayLength(), second.GetProperty("total").GetInt32()));
        foreach (var wrong in new[] { "state=Live", "audience=0", "cursor=x", "page=0", "page=x" })
            Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Client.GetAsync($"{works}?{wrong}")).StatusCode);
    }

    private static void AddWork(AyrportDbContext db, Guid id, Guid activeRelease,
        string workspaceId, DateTimeOffset now, bool published = false) => db.Works.Add(new WorkRecord
        {
            Id = id, WorkspaceId = workspaceId, Slug = "quota-" + id.ToString("N"),
            Title = "Quota game", Description = "Test", Audience = WorkAudience.Team,
            IsPublished = published, ActiveReleaseId = activeRelease,
            CreatedAt = now, UpdatedAt = now
        });

    private static void AddRelease(AyrportDbContext db, Guid workId, Guid releaseId,
        long bytes, DateTimeOffset now)
    {
        db.WorkReleases.Add(new WorkReleaseRecord
        {
            Id = releaseId, WorkId = workId, Sha256 = new string('a', 64),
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
                        ["WorkDelivery:Enabled"] = "true",
                        ["WorkDelivery:RootDomain"] = "games.localhost",
                        ["WorkDelivery:Scheme"] = "http",
                        ["WorkDelivery:Port"] = "80",
                        ["WorkDelivery:AppOrigin"] = "http://localhost"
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
            await Db.Works.Where(g => g.WorkspaceId == WorkspaceId).ExecuteDeleteAsync();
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
