using System.Net;
using System.Net.Http.Json;
using System.Text;
using Ayrport.Application.Delivery;
using Ayrport.Application.Previews;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Format;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>Playing a preview: what it can load, who has won it, and when it ends.</summary>
public sealed class PreviewLaunchTests
{
    private const string Engine = "test engine";
    private const string Page = "tide page";

    private static readonly (string, string, string)[] Files =
    [
        ("index.html", "text/html", "whole page"), ("private.txt", "text/plain", "only in the whole work"),
        ("tide/data.bin", "application/octet-stream", "shared data"),
        ("engine.wasm", "application/wasm", Engine), ("tide/index.html", "text/html", Page), ("tide/more.js", "text/javascript", "more()")
    ];

    private static readonly WorkPreview Tide = new("tide", WorkPreview.Challenge, "Tide", 30, "tide/index.html?level=1", "Ride a wave",
        Files: ["tide/index.html", "tide/data.bin", "engine.wasm"]);

    private static Task<WorkHosts> HostsAsync() => WorkHosts.CreateAsync(new()
    {
        ["WorkDelivery:SharedLibraries:0:Name"] = "Engine", ["WorkDelivery:SharedLibraries:0:Kind"] = "wasm",
        ["WorkDelivery:SharedLibraries:0:Sha256"] = AyrBuilder.Sha256(Encoding.UTF8.GetBytes(Engine))
    });

    /// <summary>A public title with two chapters, a challenge and an excerpt that goes on at the second one.</summary>
    private static Task<Guid> SeedAsync(WorkHosts hosts, AyrportDbContext db, string workspace, ContentRating? rating = null) =>
        hosts.SeedAsync(db, workspace, Files, says => says with
        {
            Entry = "index.html?start", Chapters = [new("shore", "The shore", "index.html"), new("deep", "The deep", "index.html#secret-place")],
            Previews = [Tide, new("sample", WorkPreview.Excerpt, "Sample", 15, "tide/index.html",
                    ContinueAt: "deep", Files: ["tide/index.html"])]
        }, rating: rating);

    private static readonly object Start = new { preview = "tide" };

    private static Task<HttpResponseMessage> WinAsync(HttpClient app, Guid work, LaunchedWork launch) =>
        app.PostAsync($"/api/works/{work}/launches/{launch.LaunchId}/won", null);

    private static async Task<PreviewWin> WonAsync(HttpClient app, Guid work, LaunchedWork launch)
    {
        using var response = await WinAsync(app, work, launch);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PreviewWin>())!;
    }

    private static Task<PreviewProgress?> ProgressAsync(HttpClient app, Guid work) =>
        app.GetFromJsonAsync<PreviewProgress>($"/api/works/{work}/previews/progress");

    [PostgresFact]
    public async Task A_preview_of_a_title_for_sale_loads_only_the_files_it_names_and_tells_no_other_address()
    {
        await using var hosts = await HostsAsync();
        await using var db = hosts.Db();
        var work = await SeedAsync(hosts, db, hosts.Publisher());
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.CreatorSale, true).SetProperty(w => w.CreatorProduct, "ayrport")
            .SetProperty(w => w.CreatorPrice, 500));
        var guest = hosts.People.Anonymous();
        foreach (var whole in new object[] { new { }, new { chapter = "deep" } })
            await TeamPeople.AssertProblemAsync(await LaunchedWork.AskAsync(guest, work, whole),
                HttpStatusCode.PaymentRequired, "purchase-required");

        var launch = await LaunchedWork.StartAsync(guest, work, Start);
        Assert.Equal((Tide.Entry, null, false), (launch.Entry, launch.Chapter, launch.CanSave));
        // Without the engine, which every visitor loads once for all works.
        Assert.Equal(Page.Length + "shared data".Length, launch.Bytes);
        Assert.Equal(new LaunchedPreview("tide", "challenge", "Tide", "Ride a wave", 30, null), launch.Preview);
        Assert.Equal("deep", (await LaunchedWork.StartAsync(guest, work, new { preview = "sample" })).Preview!.ContinueAt);
        // What the version doesn't say is left out, and so is what a preview has nothing to do with.
        Assert.Equal(["action", "fingerprint", "id", "language", "title", "version"],
            launch.Contents.EnumerateObject().Select(one => one.Name).Order(StringComparer.Ordinal));

        var cookie = await launch.OpenAsync(guest);
        Assert.Equal(Page, await launch.ReadAsync(guest, "tide/index.html?level=1", cookie));
        Assert.Equal("shared data", await launch.ReadAsync(guest, "tide/data.bin", cookie));
        foreach (var path in new[] { "", "index.html", "private.txt", "tide/more.js",
                "TIDE/index.html", "tide/", "tide/../index.html", "tide%2Findex.html/", "ayr.json" })
            Assert.True(await launch.StatusAsync(guest, path, cookie) == HttpStatusCode.NotFound, path);
        // The operator's engine file comes from its one shared address, as in the whole work.
        using var engine = await launch.SendAsync(guest, "engine.wasm", cookie);
        Assert.Equal(HttpStatusCode.Redirect, engine.StatusCode);
        Assert.Equal("shared.games.example.test", engine.Headers.Location!.Host);

        // Neither its page nor its cards tell where a chapter or the rest is.
        foreach (var address in new[] { $"/api/works/{work}", $"/api/works/{work}/previews", "/api/explore" })
        {
            var said = await guest.GetStringAsync(address);
            Assert.Contains(work.ToString(), said);
            foreach (var secret in new[] { "secret-place", "index.html", "private.txt", "data.bin" })
                Assert.DoesNotContain(secret, said);
        }
        // For a maker's test too, a preview is only what it names.
        var maker = hosts.People.As("publisher");
        var test = await LaunchedWork.StartAsync(maker, work, new { preview = "tide", test = true });
        Assert.Equal(HttpStatusCode.NotFound, await test.StatusAsync(guest, "private.txt", await test.OpenAsync(guest)));
    }

    /// <summary>
    /// Its version is from before the price, or nobody looked at it. The first one names a file of the whole work, the other
    /// could load all of them.
    /// </summary>
    [PostgresTheory]
    [InlineData("tide/index.html", "private.txt")]
    [InlineData]
    public async Task A_title_for_sale_shows_no_preview_of_a_version_that_gives_away_what_is_sold(params string[] files)
    {
        await using var hosts = await HostsAsync();
        await using var db = hosts.Db();
        var workspace = hosts.Publisher();
        var work = await hosts.SeedAsync(db, workspace, Files, says => says with { Previews = [Tide with { Files = files is [] ? null : files }] });
        var (guest, maker) = (hosts.People.Anonymous(), hosts.People.As("publisher"));
        var before = await LaunchedWork.StartAsync(guest, work, Start);
        var cookie = await before.OpenAsync(guest);
        Assert.Equal("only in the whole work", await before.ReadAsync(guest, "private.txt", cookie));
        string[] lists = [$"/api/works/{work}/previews", "/api/explore", "/api/explore/daily"];
        async Task<int> ListedAsync()
        {
            var listed = 0;
            foreach (var list in lists)
            {
                using var answer = await guest.GetAsync(list);
                if ((await answer.Content.ReadAsStringAsync()).Contains(work.ToString())) listed++;
            }
            return listed;
        }
        Assert.Equal(lists.Length, await ListedAsync());

        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.CreatorSale, true).SetProperty(w => w.CreatorProduct, "ayrport")
            .SetProperty(w => w.CreatorPrice, 500));
        foreach (var path in new[] { "tide/index.html", "private.txt" })
            Assert.Equal(HttpStatusCode.NotFound, await before.StatusAsync(guest, path, cookie));
        using (var refused = await LaunchedWork.AskAsync(guest, work, Start)) Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal(0, await ListedAsync());
        // Its maker still tries it.
        var test = await LaunchedWork.StartAsync(maker, work, new { preview = "tide", test = true });
        Assert.Equal(Page, await test.ReadAsync(guest, "tide/index.html", await test.OpenAsync(guest)));

        // Its next version is all right, which changes nothing for who still has the first one open.
        var next = TestVersions.Release(work, TestVersions.Says(version: "1.1.0") with { Previews = [Tide] });
        db.WorkReleases.Add(next);
        await db.SaveChangesAsync();
        await hosts.StoreAsync(db, next.Id, Files);
        await db.Previews.ExecuteUpdateAsync(set => set.SetProperty(p => p.ReleaseId, next.Id));
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.ActiveReleaseId, next.Id));
        Assert.Equal(HttpStatusCode.NotFound, await before.StatusAsync(guest, "private.txt", cookie));
        var after = await LaunchedWork.StartAsync(guest, work, Start);
        Assert.Equal(Page, await after.ReadAsync(guest, "tide/index.html", await after.OpenAsync(guest)));
        Assert.Equal(lists.Length, await ListedAsync());
    }

    [PostgresFact]
    public async Task A_win_is_the_players_own_and_counts_once_across_tabs()
    {
        await using var hosts = await HostsAsync();
        await using var db = hosts.Db();
        var work = await SeedAsync(hosts, db, hosts.Publisher());
        var (player, other, frame) = (hosts.People.As("player"), hosts.People.As("other"), hosts.People.Anonymous());
        var card = await db.Previews.Where(p => p.Name == "tide").Select(p => p.Id).SingleAsync();

        var a = await LaunchedWork.StartAsync(player, work, Start);
        // Not before it was opened, and not by anybody else or for another title.
        Assert.Equal(HttpStatusCode.NotFound, (await WinAsync(player, work, a)).StatusCode);
        await a.OpenAsync(frame);
        Assert.Equal(HttpStatusCode.NotFound, (await WinAsync(other, work, a)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await WinAsync(frame, work, a)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await WinAsync(player, Guid.NewGuid(), a)).StatusCode);
        // The whole work and an excerpt have nothing to win.
        foreach (var body in new object[] { new { }, new { preview = "sample" } })
        {
            var launch = await LaunchedWork.StartAsync(player, work, body);
            await launch.OpenAsync(frame);
            Assert.Equal(HttpStatusCode.NotFound, (await WinAsync(player, work, launch)).StatusCode);
        }
        Assert.Equal((0, 1), ((await ProgressAsync(player, work))!.CompletedIds.Count, (await ProgressAsync(player, work))!.Total));

        var b = await LaunchedWork.StartAsync(player, work, Start);
        await b.OpenAsync(frame);
        var wins = await Task.WhenAll(WonAsync(player, work, a), WonAsync(player, work, b), WonAsync(player, work, a));
        Assert.All(wins, win => Assert.Equal((card, true), (win.PreviewId, win.Completed)));
        Assert.Single(wins, win => win.FirstWin);
        Assert.Equal("player", Assert.Single(await db.PreviewCompletions.ToListAsync()).Subject);
        Assert.Equal([card], (await ProgressAsync(player, work))!.CompletedIds);
        Assert.Empty((await ProgressAsync(other, work))!.CompletedIds);
        Assert.Equal(HttpStatusCode.Unauthorized, (await frame.GetAsync($"/api/works/{work}/previews/progress")).StatusCode);
        // Winning is no play of the title, and unlocks nothing in it.
        Assert.Equal(1, await db.WorkPlayDays.SumAsync(day => day.Plays));
        Assert.False(await db.WorkAchievementUnlocks.AnyAsync());
    }

    [PostgresFact]
    public async Task What_is_loaded_ahead_counts_its_bytes_and_can_be_won_only_once_the_person_got_there()
    {
        await using var hosts = await HostsAsync();
        await using var db = hosts.Db();
        const long limit = 1024 * 1024;
        var workspace = hosts.Publisher(limits: new() { ["monthly_delivery_mb"] = 1 });
        var work = await SeedAsync(hosts, db, workspace);
        // Room for the page, once more its first byte, and nothing else. Near the limit every byte is counted by itself.
        db.Downloads.Add(TestDownloads.Of(workspace, limit - Page.Length - 1, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var (player, other, frame) = (hosts.People.As("player"), hosts.People.As("other"), hosts.People.Anonymous());
        var launch = await LaunchedWork.StartAsync(player, work, new { preview = "tide", ahead = true });
        var cookie = await launch.OpenAsync(frame);
        Assert.Equal(Page, await launch.ReadAsync(frame, "tide/index.html", cookie));
        using (var part = await launch.SendAsync(frame, "tide/index.html", cookie, headers: ("Range", "bytes=0-0")))
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(limit, await db.Downloads.SumAsync(d => d.Bytes));
        Assert.Equal(HttpStatusCode.TooManyRequests, await launch.StatusAsync(frame, "tide/data.bin", cookie));

        Assert.Equal(HttpStatusCode.NotFound, (await WinAsync(player, work, launch)).StatusCode);
        // The answer is the same for everybody, and only theirs counts.
        var shown = $"/api/works/{work}/launches/{launch.LaunchId}/shown";
        foreach (var someone in new[] { other, frame })
            Assert.Equal(HttpStatusCode.NoContent, (await someone.PostAsync(shown, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await WinAsync(player, work, launch)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await player.PostAsync(shown, null)).StatusCode);
        var first = await db.WorkLaunches.AsNoTracking().Select(l => l.ShownAt).SingleAsync();
        await player.PostAsync(shown, null);
        Assert.Equal(first, await db.WorkLaunches.AsNoTracking().Select(l => l.ShownAt).SingleAsync());
        Assert.True((await WonAsync(player, work, launch)).FirstWin);
        Assert.False(await db.WorkPlayDays.AnyAsync());
    }

    public enum End { TurnedOff, OtherVersionWithout, OtherVersionWith, SessionOver }

    [PostgresTheory]
    [InlineData(End.TurnedOff)]
    [InlineData(End.OtherVersionWithout)]
    [InlineData(End.OtherVersionWith)]
    [InlineData(End.SessionOver)]
    public async Task A_preview_that_ended_gives_no_file_no_start_and_no_win(End end)
    {
        await using var hosts = await HostsAsync();
        await using var db = hosts.Db();
        var work = await SeedAsync(hosts, db, hosts.Publisher());
        var (player, frame) = (hosts.People.As("player"), hosts.People.Anonymous());
        var open = await LaunchedWork.StartAsync(player, work, Start);
        var unused = await LaunchedWork.StartAsync(player, work, Start);
        var cookie = await open.OpenAsync(frame);
        Assert.Equal(HttpStatusCode.OK, await open.StatusAsync(frame, "tide/index.html", cookie));

        if (end == End.TurnedOff)
            Assert.Equal(HttpStatusCode.OK, (await hosts.People.As("publisher").PutAsJsonAsync(
                $"/api/workspaces/{hosts.Publisher()}/works/{work}/previews/tide", new { shown = false })).StatusCode);
        else if (end == End.SessionOver)
            await db.WorkLaunches.ExecuteUpdateAsync(set => set.SetProperty(l => l.SessionExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1))
                .SetProperty(l => l.TicketExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
        else
        {
            var next = TestVersions.Release(work,
                TestVersions.Says(version: "2.0.0") with { Previews = end == End.OtherVersionWith ? [Tide] : [] });
            db.WorkReleases.Add(next);
            await db.SaveChangesAsync();
            await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.ActiveReleaseId, next.Id));
            await new WorkReleaseStore(db).ShowPreviewsAsync(work, next.Id, next.Contents!.Previews);
        }

        // Who is in the middle of one can finish it when the next version has it too, as in a whole work.
        Assert.Equal(end == End.OtherVersionWith ? HttpStatusCode.OK : HttpStatusCode.NotFound,
            await open.StatusAsync(frame, "tide/index.html", cookie));
        using var redeemed = await unused.RedeemAsync(frame);
        Assert.Equal(end == End.OtherVersionWith ? HttpStatusCode.Conflict : HttpStatusCode.NotFound, redeemed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await WinAsync(player, work, open)).StatusCode);
        Assert.Equal(end is End.OtherVersionWith or End.SessionOver ? HttpStatusCode.OK : HttpStatusCode.NotFound,
            (await LaunchedWork.AskAsync(player, work, Start)).StatusCode);
        Assert.False(await db.PreviewCompletions.AnyAsync());
    }

    [PostgresFact]
    public async Task A_makers_test_is_for_editors_and_wins_nothing()
    {
        await using var hosts = await HostsAsync();
        await using var db = hosts.Db();
        var work = await SeedAsync(hosts, db, hosts.Publisher());
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.IsPublished, false));
        var (maker, frame) = (hosts.People.As("publisher"), hosts.People.Anonymous());
        var body = new { preview = "tide", test = true };
        Assert.Equal(HttpStatusCode.NotFound, (await LaunchedWork.AskAsync(maker, work, Start)).StatusCode);
        foreach (var someone in new[] { hosts.People.As("player"), frame })
            Assert.Equal(HttpStatusCode.NotFound, (await LaunchedWork.AskAsync(someone, work, body)).StatusCode);
        var test = await LaunchedWork.StartAsync(maker, work, body);
        Assert.False(test.CanSave);
        Assert.Equal(Page, await test.ReadAsync(frame, "tide/index.html", await test.OpenAsync(frame)));
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.IsPublished, true));
        Assert.Equal(HttpStatusCode.NotFound, (await WinAsync(maker, work, test)).StatusCode);
        Assert.False(await db.PreviewCompletions.AnyAsync());
        Assert.False(await db.WorkPlayDays.AnyAsync());
    }

    [PostgresFact]
    public async Task A_mature_title_is_in_the_feed_only_on_request_and_says_nothing_before_its_notice()
    {
        await using var hosts = await HostsAsync();
        await using var db = hosts.Db();
        var work = await SeedAsync(hosts, db, hosts.Publisher(), new(ContentRating.ForAdults, ["violence"]));
        await PlayableWorks.PictureAsync(db, work);
        await db.Previews.Where(p => p.Name == "sample").ExecuteDeleteAsync();
        var guest = hosts.People.Anonymous();
        async Task<ExploreCard[]> Feed(HttpClient client, string query) =>
            [.. (await client.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?" + query))!.Items];
        Assert.Empty(await Feed(guest, ""));
        Assert.Empty(await Feed(guest, "includeMature=false"));
        Assert.Null((await guest.GetFromJsonAsync<DailyChallenge>("/api/explore/daily"))!.Challenge);
        var asks = Assert.Single(await Feed(guest, "includeMature=true"));
        Assert.Equal((work, "Test game", "Test game", "", "en", "violence"),
            (asks.WorkId, asks.WorkTitle, asks.Title, asks.Objective, asks.Language, Assert.Single(asks.Content.Notes)));
        Assert.True(asks is { RequiresAcknowledgement: true, Cover: null, WarmupAllowed: false, Creators.Count: 0, Accessibility: null });
        Assert.DoesNotContain("Ride a wave", await guest.GetStringAsync("/api/explore?includeMature=true"));
        // The address of the card asks too.
        var alone = Assert.Single((await guest.GetFromJsonAsync<ExploreCard[]>($"/api/works/{work}/previews"))!);
        Assert.Equal((asks.PreviewId, "Test game", "", true),
            (alone.PreviewId, alone.Title, alone.Objective, alone.RequiresAcknowledgement));
        foreach (var body in new[] { Start, new { } })
            Assert.Equal(HttpStatusCode.NotFound, (await LaunchedWork.AskAsync(guest, work, body)).StatusCode);

        var player = hosts.People.As("player");
        using var confirmed = await player.PostAsJsonAsync($"/api/works/{work}/acknowledge", new { notes = new[] { "violence" } });
        player.DefaultRequestHeaders.Add("Cookie", Assert.Single(confirmed.Headers.GetValues("Set-Cookie")).Split(';')[0]);
        var shown = Assert.Single(await Feed(player, "includeMature=true"));
        Assert.Equal(("Tide", "Ride a wave", "en", false, false),
            (shown.Title, shown.Objective, shown.Language, shown.RequiresAcknowledgement, shown.ForEveryone));
        Assert.NotNull(shown.Cover);
        Assert.Empty(await Feed(player, ""));

        // The work's own address has no cookie of the app: the start knows what was confirmed.
        var play = await LaunchedWork.StartAsync(player, work, Start);
        var later = await LaunchedWork.StartAsync(player, work, Start);
        var cookie = await play.OpenAsync(guest);
        Assert.Equal(HttpStatusCode.OK, await play.StatusAsync(guest, "tide/index.html", cookie));
        await WonAsync(player, work, play);
        Assert.Empty(await Feed(player, "includeMature=true&hide=won"));
        Assert.Single(await Feed(player, "includeMature=true&hide=seen"));
        // A new notice has to be confirmed again, also by who is playing.
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.ContentNotes, new[] { "violence", "grief" }));
        Assert.Equal(HttpStatusCode.NotFound, await play.StatusAsync(guest, "tide/index.html", cookie));
        Assert.Equal(HttpStatusCode.NotFound, (await later.RedeemAsync(guest)).StatusCode);
        Assert.True(Assert.Single(await Feed(player, "includeMature=true")).RequiresAcknowledgement);
    }
}
