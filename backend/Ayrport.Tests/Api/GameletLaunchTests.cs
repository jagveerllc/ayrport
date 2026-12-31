using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Ayrport.Application.Delivery;
using Ayrport.Application.Gamelets;
using Ayrport.Application.GameServices;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

public sealed class GameletLaunchTests : IDisposable
{
    private const string Index = "test index";
    private const string PreviewIndex = "tide index";
    private const string Engine = "test engine";
    private readonly string root = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private Dictionary<string, string?> Settings(string connection) => new()
    {
        ["ConnectionStrings:Database"] = connection,
        ["Storage:Mode"] = "local",
        ["Storage:Root"] = root,
        ["GameDelivery:Enabled"] = "true",
        ["GameDelivery:RootDomain"] = "games.example.test",
        ["GameDelivery:Scheme"] = "https",
        ["GameDelivery:AppOrigin"] = "https://app.example.test",
        ["GameDelivery:SharedLibraries:0:Name"] = "Engine",
        ["GameDelivery:SharedLibraries:0:Kind"] = "wasm",
        ["GameDelivery:SharedLibraries:0:Sha256"] = Digest(Engine)
    };

    private static string Digest(string content) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private Task<TeamPeople> People() => TeamPeople.CreateAsync((connection, subject, claims) =>
        new AyrportApiFactory(Settings(connection), configure: builder => builder.UseTestSubject(subject, claims)));

    private sealed record Challenge(Guid GameId, Guid Id, Guid RevisionId)
    {
        internal string Base => $"/api/games/{GameId}/gamelets";
        internal string Launch => $"{Base}/{Id}/launch";
        internal string Complete(LaunchResult play) => $"{Base}/{Id}/launches/{play.LaunchId}/complete";
    }

    private sealed record LaunchResult(Guid LaunchId, string EmbedUrl, string ContentOrigin, string BridgeNonce,
        bool CanSave, string Entry, string Slug, Guid? ReleaseId, long? PackageBytes, string Mode)
    {
        internal string Ticket => new Uri(EmbedUrl).Fragment["#ticket=".Length..];
        internal string Session => ContentOrigin + "/__gamelet/session";
        internal string Document => ContentOrigin + "/index.html";
    }

    private async Task<Challenge> SeedAsync(TeamPeople people, AyrportDbContext db, string workspace,
        bool active = true, string[]? shared = null)
    {
        people.Accounts.Publish(workspace);
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var parent = await db.Games.SingleAsync(g => g.Id == game);
        parent.LiveAchievementsJson = parent.AchievementsJson =
            GameAchievements.Serialize([new("gold", "First win", null, false), new("secret", "Secret", null, true)]);
        var card = new GameletRecord
        {
            Id = Guid.NewGuid(), GameId = game, Slug = "tide", Slot = 1,
            CreatedAt = DateTimeOffset.UtcNow, StateToken = Guid.NewGuid()
        };
        db.Gamelets.Add(card);
        var release = db.GameReleases.Local.Single(r => r.Id == parent.ActiveReleaseId);
        var revision = await ReviewChallengeAsync(db, release, card.Id, shared);
        await db.SaveChangesAsync();
        if (active)
        {
            card.ActiveRevisionId = revision.Id;
            await db.SaveChangesAsync();
        }
        return new(game, card.Id, revision.Id);
    }

    private async Task<GameletRevisionRecord> ReviewChallengeAsync(AyrportDbContext db, GameReleaseRecord release,
        Guid slot, string[]? shared = null)
    {
        var profile = new ArtifactProfile("play", ["game"], ["achievements"], [],
            [new("tide", "challenge", "Tide", 30, "Ride a wave", Shared: shared)]);
        release.ArtifactJson = profile.ToJson();
        var files = new List<ProcessedFile>();
        foreach (var (name, content) in new[]
        {
            ("index.html", Index), ("index.pck", "full package"), ("private.txt", "Full release only"),
            ("engine.wasm", Engine), ("previews/tide/index.html", PreviewIndex), ("previews/tide/index.pck", "test package")
        })
        {
            if (shared != null && name == "previews/tide/index.pck") continue;
            var path = Path.Combine(root, release.StorageKey, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes = Encoding.UTF8.GetBytes(content);
            await File.WriteAllBytesAsync(path, bytes);
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            files.Add(new(name, bytes.Length, digest));
            // PlayableGames already supplied the parent entry on the first release.
            if (db.ReleaseFiles.Local.SingleOrDefault(f => f.ReleaseId == release.Id && f.Path == name) is { } existing)
                existing.Sha256 = digest;
            else
                db.ReleaseFiles.Add(new ReleaseFileRecord
                {
                    ReleaseId = release.Id, Path = name, Bytes = bytes.Length, Sha256 = digest
                });
        }
        var package = new ProcessedPackage("index.html", release.Sha256, files, files.Sum(f => f.Bytes));
        var declaration = new PackageDeclarations(profile).Samples.Single();
        var sample = ReleaseGameletRecord.From(release.Id, declaration, 0, package);
        db.Set<ReleaseGameletRecord>().Add(sample);
        // This trusted fixture grants the award on the reviewed revision, never via manifest or client input.
        var revision = new GameletRevisionRecord
        {
            Id = Guid.NewGuid(), ReleaseId = release.Id, GameletId = slot, Title = sample.Title,
            Objective = sample.Objective, DurationSeconds = sample.DurationSeconds, Sha256 = sample.Sha256,
            AchievementId = "gold", CreatedAt = DateTimeOffset.UtcNow
        };
        db.GameletRevisions.Add(revision);
        return revision;
    }

    private static async Task<LaunchResult> LaunchAsync(HttpClient app, Challenge card, bool preview = false)
    {
        using var response = await app.PostAsJsonAsync(card.Launch, new { card.RevisionId, preview });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
        var launch = (await response.Content.ReadFromJsonAsync<LaunchResult>())!;
        Assert.StartsWith($"https://g-l{launch.LaunchId:N}.games.example.test", launch.ContentOrigin);
        Assert.StartsWith(launch.ContentOrigin + "/__gamelet#ticket=", launch.EmbedUrl);
        Assert.True(LaunchTokens.IsWellFormed(launch.Ticket));
        Assert.True(LaunchTokens.IsWellFormed(launch.BridgeNonce));
        return launch;
    }

    private static async Task<string> RedeemAsync(HttpClient frame, LaunchResult play)
    {
        using var response = await frame.PostAsJsonAsync(play.Session, new { play.Ticket });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("challenge", play.Mode);
        // The page that starts the round hands the slug to the game, which can't tell its rounds apart without it.
        Assert.Equal(play.Slug, Assert.Single(response.Headers.GetValues("X-Ayrport-Gamelet")));
        Assert.Equal(play.PackageBytes?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Assert.Single(response.Headers.GetValues("X-Ayrport-Package-Bytes")));
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("__Host-ayrport-gamelet=", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("partitioned", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", cookie, StringComparison.OrdinalIgnoreCase);
        return cookie.Split(';')[0];
    }

    private static Task<HttpResponseMessage> OpenAsync(HttpClient frame, string url, string cookie, bool head = false)
    {
        var request = new HttpRequestMessage(head ? HttpMethod.Head : HttpMethod.Get, url);
        request.Headers.Add("Cookie", cookie);
        return frame.SendAsync(request);
    }

    [PostgresFact]
    public async Task Guest_plays_only_on_a_fresh_isolated_origin_with_a_single_use_ticket()
    {
        await using var people = await People();
        await using var db = people.Db();
        var card = await SeedAsync(people, db, await PlayableGames.PersonalAsync(people.As("publisher")));
        var guest = people.Anonymous();
        var play = await LaunchAsync(guest, card);
        var other = await LaunchAsync(guest, card);
        Assert.False(play.CanSave);
        Assert.NotEqual(other.ContentOrigin, play.ContentOrigin);
        Assert.NotEqual(other.BridgeNonce, play.BridgeNonce);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/__gamelet")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(play.ContentOrigin + "/api/config")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync(other.Session, new { play.Ticket })).StatusCode);
        using var bootstrap = await guest.GetAsync(play.EmbedUrl);
        Assert.Equal(HttpStatusCode.OK, bootstrap.StatusCode);
        var script = await bootstrap.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Index, script);
        Assert.DoesNotContain(PreviewIndex, script);
        Assert.DoesNotContain(play.Ticket, script);
        Assert.Contains("history.replaceState", script);
        Assert.Contains("frame-ancestors https://app.example.test",
            Assert.Single(bootstrap.Headers.GetValues("Content-Security-Policy")));
        var cookie = await RedeemAsync(guest, play);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync(play.Session, new { play.Ticket })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(play.Document)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(guest, "/index.html", cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(guest, other.Document, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(guest, play.ContentOrigin + "/private.txt", cookie)).StatusCode);
        using var response = await OpenAsync(guest, play.Document, cookie);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(PreviewIndex, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        var csp = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("frame-ancestors https://app.example.test", csp);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(card.Base + "/progress")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync(card.Complete(play), new { outcome = "won" })).StatusCode);
        Assert.Empty(await db.GameletCompletions.ToListAsync());
    }

    [PostgresFact]
    public async Task Only_the_served_player_can_claim_a_win_and_the_parent_award_is_set_once_across_tabs()
    {
        await using var people = await People();
        await using var db = people.Db();
        var card = await SeedAsync(people, db, await PlayableGames.PersonalAsync(people.As("publisher")));
        var player = people.As("player");
        var other = people.As("someone-else");
        var frame = people.Anonymous();
        var a = await LaunchAsync(player, card);
        Assert.True(a.CanSave);
        var cookie = await RedeemAsync(frame, a);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, a.Document, cookie, head: true)).StatusCode);
        var report = new { outcome = "won", achievementId = "secret" };
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(card.Complete(a), report)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, a.Document, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(card.Complete(a), report)).StatusCode);
        await TeamPeople.AssertProblemAsync(await player.PostAsJsonAsync(card.Complete(a), new { outcome = "lost" }),
            HttpStatusCode.BadRequest, "invalid-request");
        var b = await LaunchAsync(player, card);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, b.Document, await RedeemAsync(frame, b))).StatusCode);
        var responses = await Task.WhenAll(player.PostAsJsonAsync(card.Complete(a), report),
            player.PostAsJsonAsync(card.Complete(b), report), player.PostAsJsonAsync(card.Complete(a), report));
        var wins = await Task.WhenAll(responses.Select(async r =>
        {
            Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
            return (await r.Content.ReadFromJsonAsync<GameletWin>())!;
        }));
        Assert.All(wins, win => Assert.True(win.Completed));
        Assert.Equal("gold", Assert.Single(wins, w => w.FirstWin).AchievementId);
        Assert.All(wins.Where(w => !w.FirstWin), win => Assert.Null(win.AchievementId));
        Assert.Single(await db.GameletCompletions.ToListAsync());
        var progress = (await player.GetFromJsonAsync<GameletProgress>(card.Base + "/progress"))!;
        Assert.Equal(1, progress.Total);
        Assert.Equal(card.Id, Assert.Single(progress.CompletedIds));
        Assert.Empty((await other.GetFromJsonAsync<GameletProgress>(card.Base + "/progress"))!.CompletedIds);
        var fullGame = (await player.GetFromJsonAsync<GameAchievementsView>($"/api/games/{card.GameId}/achievements"))!;
        Assert.Equal(1, fullGame.Unlocked);
        Assert.Equal("gold", Assert.Single(fullGame.Achievements).Id);
        Assert.False(Assert.Single(await db.GameAchievementUnlocks.ToListAsync()).Preview);

        // A publisher can withdraw an award after a launch. A stale draft must never grant it.
        var late = await LaunchAsync(other, card);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, late.Document, await RedeemAsync(frame, late))).StatusCode);
        await db.Games.Where(g => g.Id == card.GameId)
            .ExecuteUpdateAsync(s => s.SetProperty(g => g.LiveAchievementsJson, (string?)null));
        using var completed = await other.PostAsJsonAsync(card.Complete(late), report);
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        var lateWin = (await completed.Content.ReadFromJsonAsync<GameletWin>())!;
        Assert.True(lateWin.FirstWin);
        Assert.Null(lateWin.AchievementId);
        Assert.Single(await db.GameAchievementUnlocks.ToListAsync());
    }

    [PostgresFact]
    public async Task A_mature_game_is_in_the_feed_only_on_request_and_says_nothing_before_its_notice()
    {
        await using var people = await People();
        await using var db = people.Db();
        var card = await SeedAsync(people, db, await PlayableGames.PersonalAsync(people.As("publisher")));
        await PlayableGames.PictureAsync(db, card.GameId);
        var game = await db.Games.SingleAsync(g => g.Id == card.GameId);
        (game.LiveSuitability, game.LiveContentNotes) = (ContentRating.Mature, "Violence");
        await db.SaveChangesAsync();
        var guest = people.Anonymous();
        async Task<ExploreCard[]> Feed(HttpClient client, string query) =>
            [.. (await client.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?" + query))!.Items];
        Assert.Empty(await Feed(guest, "kinds=game"));
        Assert.Empty(await Feed(guest, "includeMature=false"));
        Assert.Null((await guest.GetFromJsonAsync<DailyChallenge>("/api/explore/daily"))!.Challenge);
        var asks = Assert.Single(await Feed(guest, "includeMature=true"));
        Assert.Equal((card.GameId, card.Id, "Test game", "Test game", "", "Violence"),
            (asks.GameId, asks.GameletId, asks.GameTitle, asks.Title, asks.Objective, asks.ContentNotes));
        Assert.Equal((true, null, null, false), (asks.RequiresAcknowledgement, asks.Cover, asks.AchievementId, asks.WarmupAllowed));
        var sent = await guest.GetStringAsync("/api/explore?includeMature=true");
        Assert.DoesNotContain("Ride a wave", sent);
        Assert.DoesNotContain("tide", sent, StringComparison.OrdinalIgnoreCase);
        // The address of the card asks too.
        Assert.Equal(asks, Assert.Single((await guest.GetFromJsonAsync<ExploreCard[]>(card.Base))!));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync(card.Launch, new { card.RevisionId })).StatusCode);

        var player = people.As("player");
        using var confirmed = await player.PostAsJsonAsync($"/api/games/{card.GameId}/acknowledge", new { contentNotes = "Violence" });
        player.DefaultRequestHeaders.Add("Cookie", Assert.Single(confirmed.Headers.GetValues("Set-Cookie")).Split(';')[0]);
        var shown = Assert.Single(await Feed(player, "includeMature=true"));
        Assert.Equal(("Tide", "Ride a wave", false), (shown.Title, shown.Objective, shown.RequiresAcknowledgement));
        Assert.NotNull(shown.Cover);
        Assert.False(shown.ForEveryone);
        Assert.Empty(await Feed(player, ""));
        Assert.Equal("Tide", Assert.Single((await player.GetFromJsonAsync<ExploreCard[]>(card.Base))!).Title);

        // The game's own origin has no cookie of the app: the launch knows what was confirmed.
        var frame = people.Anonymous();
        var play = await LaunchAsync(player, card);
        var later = await LaunchAsync(player, card);
        var cookie = await RedeemAsync(frame, play);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, play.Document, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await player.PostAsJsonAsync(card.Complete(play), new { outcome = "won" })).StatusCode);
        Assert.Empty(await Feed(player, "includeMature=true&hide=won"));
        Assert.Single(await Feed(player, "includeMature=true&hide=seen"));
        // A new notice has to be confirmed again, also by who is playing.
        game.LiveContentNotes = "Violence and grief";
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(frame, play.Document, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await frame.PostAsJsonAsync(later.Session, new { later.Ticket })).StatusCode);
        Assert.True(Assert.Single(await Feed(player, "includeMature=true")).RequiresAcknowledgement);
    }

    [PostgresFact]
    public async Task Draft_preview_requires_the_right_workspace_and_never_allows_progress()
    {
        await using var people = await People();
        await using var db = people.Db();
        var owner = people.As("publisher");
        var workspace = await PlayableGames.PersonalAsync(owner);
        var card = await SeedAsync(people, db, workspace, active: false);
        var preview = new { card.RevisionId, preview = true };
        var frame = people.Anonymous();
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync(card.Launch, new { card.RevisionId })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await people.As("player").PostAsJsonAsync(card.Launch, preview)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await frame.PostAsJsonAsync(card.Launch, preview)).StatusCode);
        var play = await LaunchAsync(owner, card, preview: true);
        Assert.False(play.CanSave);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, play.Document, await RedeemAsync(frame, play))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync(card.Complete(play), new { outcome = "won" })).StatusCode);

        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        var key = await TestKeys.MakeAsync(owner, workspace);
        using var script = host.ClientFor(key);
        var authorized = await LaunchAsync(script, card, preview: true);
        Assert.False(authorized.CanSave);
        Assert.DoesNotContain(key.Secret, authorized.EmbedUrl);
        Assert.Equal(HttpStatusCode.OK,
            (await OpenAsync(frame, authorized.Document, await RedeemAsync(frame, authorized))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await script.PostAsJsonAsync(card.Launch, new { card.RevisionId })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await script.GetAsync(card.Base + "/progress")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await script.PostAsJsonAsync(card.Complete(authorized), new { outcome = "won" })).StatusCode);
        var menu = await FullGameAsync(owner, card);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await script.PostAsJsonAsync(menu.Complete(card), new { outcome = "won" })).StatusCode);
        var other = await SeedAsync(people, db, people.Accounts.Team("second-workspace", "publisher"));
        Assert.Equal(HttpStatusCode.NotFound, (await script.PostAsJsonAsync(other.Launch, new { other.RevisionId, preview = true })).StatusCode);
        Assert.Empty(await db.GameletCompletions.ToListAsync());
        Assert.Empty(await db.GameAchievementUnlocks.ToListAsync());
    }

    [PostgresFact]
    public async Task Expiry_and_removing_a_live_revision_revoke_content_and_unearned_progress()
    {
        await using var people = await People();
        await using var db = people.Db();
        var card = await SeedAsync(people, db, await PlayableGames.PersonalAsync(people.As("publisher")));
        var player = people.As("player");
        var frame = people.Anonymous();
        var expired = await LaunchAsync(player, card);
        var a = await LaunchAsync(player, card);
        var b = await LaunchAsync(player, card);
        var c = await LaunchAsync(player, card);
        var cookie = await RedeemAsync(frame, a);
        var secondCookie = await RedeemAsync(frame, b);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, a.Document, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, b.Document, secondCookie)).StatusCode);
        var past = DateTimeOffset.UtcNow.AddHours(-1);
        await db.GameletLaunches.Where(l => l.Id == expired.LaunchId).ExecuteUpdateAsync(s => s.SetProperty(l => l.IssuedAt, past));
        Assert.Equal(HttpStatusCode.NotFound, (await frame.PostAsJsonAsync(expired.Session, new { expired.Ticket })).StatusCode);
        await db.GameletLaunches.Where(l => l.Id == a.LaunchId).ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, past));
        var report = new { outcome = "won" };
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(card.Complete(a), report)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(frame, a.Document, cookie)).StatusCode);
        await db.Gamelets.Where(g => g.Id == card.Id).ExecuteUpdateAsync(s => s.SetProperty(g => g.ActiveRevisionId, (Guid?)null));
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(frame, b.Document, secondCookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await frame.PostAsJsonAsync(c.Session, new { c.Ticket })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(card.Complete(b), report)).StatusCode);
        Assert.Empty(await db.GameletCompletions.ToListAsync());
        Assert.Empty(await db.GameAchievementUnlocks.ToListAsync());
    }

    [PostgresFact]
    public async Task A_challenge_loads_the_files_that_its_manifest_shares_and_nothing_else_of_the_release()
    {
        await using var people = await People();
        await using var db = people.Db();
        var card = await SeedAsync(people, db, await PlayableGames.PersonalAsync(people.As("publisher")),
            shared: ["index.pck", "engine.wasm"]);
        var frame = people.Anonymous();
        var play = await LaunchAsync(frame, card);
        Assert.Equal("full package".Length, play.PackageBytes);
        var cookie = await RedeemAsync(frame, play);
        async Task<string> Read(string path) =>
            await (await OpenAsync(frame, play.ContentOrigin + "/" + path, cookie)).Content.ReadAsStringAsync();
        Assert.Equal("full package", await Read("index.pck"));
        // The page is always the preview's own.
        Assert.Equal(PreviewIndex, await Read("index.html"));
        foreach (var path in new[] { "private.txt", "ayrport-game.json", "INDEX.pck", "previews/tide/index.html" })
            Assert.Equal(HttpStatusCode.NotFound,
                (await OpenAsync(frame, play.ContentOrigin + "/" + path, cookie)).StatusCode);
        // The operator's engine file comes from its one shared address, as in the whole game.
        using var engine = await OpenAsync(frame, play.ContentOrigin + "/engine.wasm", cookie);
        Assert.Equal(HttpStatusCode.Redirect, engine.StatusCode);
        Assert.Equal("shared.games.example.test", engine.Headers.Location!.Host);
        Assert.Equal($"/_shared/{Digest(Engine)}/library.wasm", engine.Headers.Location.AbsolutePath);
        // The approval covers the shared files: another release that shares more isn't the reviewed one.
        var release = await db.GameReleases.SingleAsync(r => r.Id == play.ReleaseId);
        var before = (await db.GameletRevisions.SingleAsync(r => r.Id == card.RevisionId)).Sha256;
        db.Set<ReleaseGameletRecord>().RemoveRange(db.Set<ReleaseGameletRecord>().Where(d => d.ReleaseId == release.Id));
        await db.SaveChangesAsync();
        var wider = await ReviewChallengeAsync(db, release, card.Id, ["index.pck", "engine.wasm", "private.txt"]);
        Assert.NotEqual(before, wider.Sha256);
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(frame, play.ContentOrigin + "/index.pck", cookie)).StatusCode);
    }

    private static async Task SeedDeliveryUsageAsync(TestAccounts accounts, AyrportDbContext db, string workspace,
        long baseline)
    {
        // Near the limit the meter counts exact bytes and takes nothing ahead.
        accounts.Publish(workspace, limits: new() { ["monthly_delivery_mb"] = 1 });
        db.Downloads.Add(TestDownloads.Of(workspace, baseline, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
    }

    [PostgresFact]
    public async Task Project_warmup_is_metered_without_play_or_progress_and_never_crosses_release_boundaries()
    {
        await using var people = await People();
        await using var db = people.Db();
        var workspace = await PlayableGames.PersonalAsync(people.As("publisher"));
        var card = await SeedAsync(people, db, workspace);
        const long baseline = 1024 * 1024 - 24;
        await SeedDeliveryUsageAsync(people.Accounts, db, workspace, baseline);
        var player = people.As("player");
        var frame = people.Anonymous();
        var a = await LaunchAsync(player, card);
        var b = await LaunchAsync(player, card);
        Assert.Equal("project", a.Entry);
        Assert.Equal("tide", a.Slug);
        Assert.Equal("test package".Length, a.PackageBytes);
        Assert.Equal((await db.Games.SingleAsync(g => g.Id == card.GameId)).ActiveReleaseId, a.ReleaseId);
        var cookie = await RedeemAsync(frame, a);
        var pack = a.ContentOrigin + "/index.pck";
        var report = new { outcome = "won" };
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(frame, a.ContentOrigin + "/api/config", cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(frame, b.Document, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, a.Document, cookie, head: true)).StatusCode);
        var data = await OpenAsync(frame, pack, cookie);
        Assert.Equal(HttpStatusCode.OK, data.StatusCode);
        Assert.True(data.Headers.CacheControl?.NoStore);
        Assert.Equal("test package", await data.Content.ReadAsStringAsync());
        Assert.Equal(baseline + 12, await db.Downloads.SumAsync(d => d.Bytes));
        Assert.Null((await db.GameletLaunches.AsNoTracking().SingleAsync(l => l.Id == a.LaunchId)).ServedAt);
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(card.Complete(a), report)).StatusCode);
        using var range = new HttpRequestMessage(HttpMethod.Get, a.Document);
        range.Headers.Add("Cookie", cookie);
        range.Headers.Range = new(0, 0);
        Assert.Equal(HttpStatusCode.PartialContent, (await frame.SendAsync(range)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(card.Complete(a), report)).StatusCode);
        Assert.Equal(PreviewIndex, await (await OpenAsync(frame, a.Document, cookie)).Content.ReadAsStringAsync());
        Assert.Equal(baseline + 23, await db.Downloads.SumAsync(d => d.Bytes));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await OpenAsync(frame, pack, cookie)).StatusCode);
        var win = await player.PostAsJsonAsync(card.Complete(a), report);
        Assert.Equal("gold", (await win.Content.ReadFromJsonAsync<GameletWin>())!.AchievementId);
        Assert.False(await db.GameLaunches.AnyAsync());
        Assert.False(await db.GamePlayDays.AnyAsync());
        var next = Guid.NewGuid();
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = next, GameId = card.GameId, Sha256 = new string('d', 64), StorageKey = "releases/" + next.ToString("N"),
            ArtifactJson = Ayrport.Application.Works.ArtifactOutput.DefaultManifest,
            IsValidated = true, CreatedAt = DateTimeOffset.UtcNow, ValidatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        await db.Games.Where(g => g.Id == card.GameId).ExecuteUpdateAsync(q => q.SetProperty(g => g.ActiveReleaseId, next));
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync(frame, pack, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await frame.PostAsJsonAsync(b.Session, new { b.Ticket })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(card.Complete(a), report)).StatusCode);
        Assert.Equal(0, (await player.GetFromJsonAsync<GameletProgress>(card.Base + "/progress"))!.Total);
        Assert.Equal(card.Id, (await db.GameletCompletions.SingleAsync()).GameletId);
        await db.Games.Where(g => g.Id == card.GameId).ExecuteUpdateAsync(q => q.SetProperty(g => g.ActiveReleaseId, a.ReleaseId));
        Assert.Equal(card.Id, Assert.Single((await player.GetFromJsonAsync<GameletProgress>(card.Base + "/progress"))!.CompletedIds));
    }

    private sealed record FullGame(string ContentOrigin, string EmbedUrl)
    {
        internal Guid Id => Guid.ParseExact(new Uri(ContentOrigin).Host.Split('.')[0][3..], "N");
        internal string Document => ContentOrigin + "/index.html";
        internal string Complete(Challenge card) =>
            $"/api/games/{card.GameId}/launches/{Id}/gamelets/tide/complete";

        internal async Task<string> RedeemAsync(HttpClient frame)
        {
            var ticket = new Uri(EmbedUrl).Fragment["#ticket=".Length..];
            using var response = await frame.PostAsJsonAsync(ContentOrigin + "/__session", new { ticket });
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
            Assert.StartsWith("__Host-ayrport-game=", cookie);
            return cookie.Split(';')[0];
        }
    }

    private static async Task<FullGame> FullGameAsync(HttpClient app, Challenge card, bool preview = false)
    {
        var query = preview ? "?preview=true" : "";
        using var response = await app.PostAsync($"/api/games/{card.GameId}/launch{query}", null);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<FullGame>())!;
    }

    [PostgresFact]
    public async Task In_game_menu_and_Explore_share_progress_only_after_full_delivery_to_the_same_player()
    {
        await using var people = await People();
        await using var db = people.Db();
        var workspace = await PlayableGames.PersonalAsync(people.As("publisher"));
        var card = await SeedAsync(people, db, workspace);
        // 1 range byte + 12 package bytes + two 10-byte entry pages consume the last allowance.
        const long cap = 1024 * 1024;
        await SeedDeliveryUsageAsync(people.Accounts, db, workspace, cap - 33);
        var player = people.As("player");
        var frame = people.Anonymous();
        var menu = await FullGameAsync(player, card);
        var post = menu.Complete(card);
        var win = new { outcome = "won", achievementId = "secret" };
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(post, win)).StatusCode);
        var cookie = await menu.RedeemAsync(frame);
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(post, win)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, menu.Document, cookie, head: true)).StatusCode);
        using var range = new HttpRequestMessage(HttpMethod.Get, menu.Document);
        range.Headers.Add("Cookie", cookie);
        range.Headers.Range = new(0, 0);
        Assert.Equal(HttpStatusCode.PartialContent, (await frame.SendAsync(range)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, menu.ContentOrigin + "/index.pck", cookie)).StatusCode);
        Assert.Null((await db.GameLaunches.AsNoTracking().SingleAsync()).ServedAt);
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(post, win)).StatusCode);
        Assert.Equal(Index, await (await OpenAsync(frame, menu.Document, cookie)).Content.ReadAsStringAsync());
        Assert.NotNull((await db.GameLaunches.AsNoTracking().SingleAsync()).ServedAt);
        Assert.Equal(HttpStatusCode.Unauthorized, (await frame.PostAsJsonAsync(post, win)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await people.As("other").PostAsJsonAsync(post, win)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(post.Replace("tide", "other"), win)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(
            menu.Complete(card with { GameId = Guid.NewGuid() }), win)).StatusCode);
        await TeamPeople.AssertProblemAsync(await player.PostAsJsonAsync(post, new { outcome = "lost" }),
            HttpStatusCode.BadRequest, "invalid-request");
        Assert.False(await db.GameletCompletions.AnyAsync());
        Assert.False(await db.GameletLaunches.AnyAsync());

        var feed = await LaunchAsync(player, card);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, feed.Document, await RedeemAsync(frame, feed))).StatusCode);
        Assert.Equal(cap, await db.Downloads.SumAsync(d => d.Bytes));
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(
            post.Replace(menu.Id.ToString(), feed.LaunchId.ToString()), win)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(
            card.Complete(feed with { LaunchId = menu.Id }), win)).StatusCode);
        var responses = await Task.WhenAll(player.PostAsJsonAsync(post, win), player.PostAsJsonAsync(post, win));
        var wins = await Task.WhenAll(responses.Select(async r =>
        {
            Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
            return (await r.Content.ReadFromJsonAsync<GameletWin>())!;
        }));
        Assert.All(wins, w => Assert.True(w.Completed));
        Assert.Equal("gold", Assert.Single(wins, w => w.FirstWin).AchievementId);
        Assert.Null(Assert.Single(wins, w => !w.FirstWin).AchievementId);
        using var repeated = await player.PostAsJsonAsync(card.Complete(feed), win);
        Assert.Equal(new GameletWin(card.GameId, card.Id, true, false, null),
            await repeated.Content.ReadFromJsonAsync<GameletWin>());
        Assert.Single(await db.GameletCompletions.ToListAsync());
        Assert.False(Assert.Single(await db.GameAchievementUnlocks.ToListAsync()).Preview);
        var progress = (await player.GetFromJsonAsync<GameletProgress>(card.Base + "/progress"))!;
        Assert.Equal(card.Id, Assert.Single(progress.CompletedIds));
        await db.GameLaunches.ExecuteUpdateAsync(q =>
            q.SetProperty(l => l.SessionExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(post, win)).StatusCode);
    }

    [PostgresFact]
    public async Task In_game_win_requires_a_live_project_revision_and_the_exact_delivered_release()
    {
        await using var people = await People();
        await using var db = people.Db();
        var owner = people.As("publisher");
        var card = await SeedAsync(people, db, await PlayableGames.PersonalAsync(owner));
        var frame = people.Anonymous();
        var win = new { outcome = "won" };
        var preview = await FullGameAsync(owner, card, preview: true);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, preview.Document, await preview.RedeemAsync(frame))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync(preview.Complete(card), win)).StatusCode);
        var menu = await FullGameAsync(owner, card);
        Assert.Equal(HttpStatusCode.OK, (await OpenAsync(frame, menu.Document, await menu.RedeemAsync(frame))).StatusCode);
        var post = menu.Complete(card);
        var cards = db.Gamelets.Where(t => t.Id == card.Id);
        await cards.ExecuteUpdateAsync(q => q.SetProperty(t => t.ActiveRevisionId, (Guid?)null));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync(post, win)).StatusCode);
        await cards.ExecuteUpdateAsync(q => q.SetProperty(t => t.ActiveRevisionId, card.RevisionId));
        var games = db.Games.Where(g => g.Id == card.GameId);
        await games.ExecuteUpdateAsync(q => q.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync(post, win)).StatusCode);
        await games.ExecuteUpdateAsync(q => q.SetProperty(g => g.HiddenAt, (DateTimeOffset?)null));
        await db.Set<ReleaseGameletRecord>().ExecuteUpdateAsync(q => q.SetProperty(d => d.Sha256, new string('f', 64)));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync(post, win)).StatusCode);

        // Identical preview files still need approval on a new release. Old sessions cannot claim it.
        var next = Guid.NewGuid();
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = next, GameId = card.GameId, Sha256 = new string('d', 64), StorageKey = "releases/" + next.ToString("N"),
            IsValidated = true, CreatedAt = DateTimeOffset.UtcNow, ValidatedAt = DateTimeOffset.UtcNow
        });
        var reviewed = await ReviewChallengeAsync(db, db.GameReleases.Local.Single(r => r.Id == next), card.Id);
        await db.SaveChangesAsync();
        await games.ExecuteUpdateAsync(q => q.SetProperty(g => g.ActiveReleaseId, next));
        Assert.Equal(0, (await owner.GetFromJsonAsync<GameletProgress>(card.Base + "/progress"))!.Total);
        await cards.ExecuteUpdateAsync(q => q.SetProperty(t => t.ActiveRevisionId, reviewed.Id));
        Assert.Equal(1, (await owner.GetFromJsonAsync<GameletProgress>(card.Base + "/progress"))!.Total);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync(post, win)).StatusCode);
        Assert.False(await db.GameletCompletions.AnyAsync());
        Assert.False(await db.GameAchievementUnlocks.AnyAsync());
    }
}
