using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Plays;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ayrport.Tests.Access;

/// <summary>
/// Plays against PostgreSQL: what <see cref="PlayStatsStore"/> counts per game and day, the studio's view of it (its
/// editors only), a player's "Recently played" (games they may still play, newest first), and what deleting their data
/// takes away.
/// </summary>
public sealed class PlayStatsPostgresTests
{
    [PostgresFact]
    public async Task Plays_are_counted_per_day_and_player_shown_to_the_studio_and_erased_with_the_player()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1", "pub@example.com");
        var player = people.As("player-1", "player@example.com");
        var stranger = people.As("stranger-1", "stranger@example.com");
        var workspace = await PlayableGames.PersonalAsync(publisher);
        var now = DateTimeOffset.UtcNow;
        Guid game, other, hidden;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Counted");
            other = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Earlier");
            hidden = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Unpublished later");
            var plays = new PlayStatsStore(db, NullLogger<PlayStatsStore>.Instance);
            await plays.RecordAsync(Play(game, "player-1", now));
            await plays.RecordAsync(Play(game, "player-1", now));
            await plays.RecordAsync(Play(game, "player-2", now));
            await plays.RecordAsync(Play(game, null, now));
            await plays.RecordAsync(Play(game, "player-1", now.AddDays(-3)));
            await plays.RecordAsync(Play(game, "player-3", now.AddDays(-40)));
            await plays.RecordAsync(Play(other, "player-1", now.AddHours(-1)));
            await plays.RecordAsync(Play(hidden, "player-1", now.AddMinutes(-1)));
            // A game that is gone by the time the play is counted: the play isn't refused, it just isn't counted.
            await plays.RecordAsync(Play(Guid.NewGuid(), "player-1", now));
            // More recent plays of offline titles must not displace the remaining accessible works.
            for (var i = 0; i < 12; i++)
                await plays.RecordAsync(Play(await PlayableGames.SeedAsync(db, workspace, GameAudience.Public,
                    published: false, profile: new("read", ["story"], [], [], [])), "player-1", now.AddMinutes(1)));
            await db.Games.Where(g => g.Id == hidden)
                .ExecuteUpdateAsync(set => set.SetProperty(g => g.IsPublished, false));
        }

        var stats = await publisher.GetFromJsonAsync<JsonElement>($"/api/workspaces/{workspace}/games/{game}/stats");
        Assert.Equal(30, stats.GetProperty("days").GetInt32());
        var daily = stats.GetProperty("daily").EnumerateArray().ToList();
        Assert.Equal(30, daily.Count);
        var today = daily[^1];
        Assert.Equal(DateOnly.FromDateTime(now.UtcDateTime).ToString("yyyy-MM-dd"), today.GetProperty("day").GetString());
        Assert.Equal((4, 3, 2), (today.GetProperty("plays").GetInt32(), today.GetProperty("signedInPlays").GetInt32(),
            today.GetProperty("players").GetInt32()));
        Assert.Equal(1, daily[^4].GetProperty("plays").GetInt32());
        Assert.Equal(0, daily[^2].GetProperty("plays").GetInt32());
        Assert.Equal(5, stats.GetProperty("plays").GetInt32());
        Assert.Equal(4, stats.GetProperty("signedInPlays").GetInt32());
        // Distinct over the window: player-1 played on two days and counts once; player-3 is outside it.
        Assert.Equal(2, stats.GetProperty("players").GetInt32());
        Assert.Equal(1, stats.GetProperty("returningPlayers").GetInt32());
        Assert.Equal(6, stats.GetProperty("allTimePlays").GetInt64());

        var week = await publisher.GetFromJsonAsync<JsonElement>(
            $"/api/workspaces/{workspace}/games/{game}/stats?days=7");
        Assert.Equal(7, week.GetProperty("daily").GetArrayLength());
        Assert.Equal(5, week.GetProperty("plays").GetInt32());
        await TeamPeople.AssertProblemAsync(
            await publisher.GetAsync($"/api/workspaces/{workspace}/games/{game}/stats?days=31"),
            HttpStatusCode.BadRequest, "invalid-request");
        await TeamPeople.AssertProblemAsync(
            await publisher.GetAsync($"/api/workspaces/{workspace}/games/{game}/stats?days=0"),
            HttpStatusCode.BadRequest, "invalid-request");
        // Only the game's editors: not its players, and not through another workspace's address.
        await TeamPeople.AssertProblemAsync(
            await player.GetAsync($"/api/workspaces/{workspace}/games/{game}/stats"), HttpStatusCode.NotFound,
            "not-found");
        var strangerWorkspace = await PlayableGames.PersonalAsync(stranger);
        await TeamPeople.AssertProblemAsync(
            await stranger.GetAsync($"/api/workspaces/{strangerWorkspace}/games/{game}/stats"),
            HttpStatusCode.NotFound, "not-found");

        // Recently played: the games player-1 may still play, newest first.
        var recent = await player.GetAsync("/api/me/recent-games");
        Assert.Equal("no-store", recent.Headers.CacheControl?.ToString());
        var games = (await recent.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        Assert.Equal([game.ToString(), other.ToString()],
            games.Select(g => g.GetProperty("game").GetProperty("id").GetString()!).ToArray());
        Assert.Equal("Counted", games[0].GetProperty("game").GetProperty("title").GetString());
        Assert.Empty((await stranger.GetFromJsonAsync<JsonElement>("/api/me/recent-games")).EnumerateArray());

        var deleted = await player.PostAsJsonAsync("/api/me/data/delete", new { confirm = "player@example.com" });
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(15, (await deleted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted")
            .GetProperty("playHistory").GetInt32());
        await using (var db = people.Db())
        {
            Assert.False(await db.PlayerRecentGames.AnyAsync(r => r.Subject == "player-1"));
            var hash = PlayStatsStore.SubjectHash("player-1");
            Assert.False(await db.GameDayPlayers.AnyAsync(p => p.SubjectHash == hash));
            Assert.True(await db.GameDayPlayers.AnyAsync(p => p.SubjectHash == PlayStatsStore.SubjectHash("player-2")));
        }
        // The days' counts stay; only who played goes.
        var after = await publisher.GetFromJsonAsync<JsonElement>($"/api/workspaces/{workspace}/games/{game}/stats");
        Assert.Equal(5, after.GetProperty("plays").GetInt32());
        Assert.Equal(1, after.GetProperty("players").GetInt32());
    }

    [PostgresFact]
    public async Task The_player_page_says_how_a_play_went_and_only_for_its_own_launch()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1", "pub@example.com");
        var player = people.As("player-1", "player@example.com");
        var other = people.As("player-2", "other@example.com");
        var anonymous = people.Anonymous();
        var workspace = await PlayableGames.PersonalAsync(publisher);
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Timed");
        var release = (await db.Games.SingleAsync(g => g.Id == game)).ActiveReleaseId!.Value;
        await db.GameReleases.Where(r => r.Id == release).ExecuteUpdateAsync(s => s.SetProperty(r => r.Version, "1.4.0"));
        db.ReleaseFiles.Add(new ReleaseFileRecord
        {
            ReleaseId = release, Path = "js/game.js", Bytes = 10, Sha256 = new string('a', 64)
        });
        await db.SaveChangesAsync();
        var store = new PlayStatsStore(db, NullLogger<PlayStatsStore>.Instance);
        var old = Guid.NewGuid();

        async Task<Guid> Start(string? subject, Guid? build = null, bool preview = false)
        {
            var play = Play(game, subject, DateTimeOffset.UtcNow) with { ReleaseId = build ?? release };
            db.GameLaunches.Add(new GameLaunchRecord
            {
                Id = play.LaunchId, GameId = game, ReleaseId = play.ReleaseId, Subject = subject, Preview = preview,
                TicketHash = play.LaunchId.ToString("N") + new string('0', 32), TicketExpiresAt = play.At,
                RedeemedAt = play.At, SessionExpiresAt = play.At.AddHours(2)
            });
            await db.SaveChangesAsync();
            if (!preview) await store.RecordAsync(play);
            return play.LaunchId;
        }

        async Task Report(HttpClient client, Guid launch, object body, Guid? of = null)
        {
            using var response = await client.PostAsJsonAsync($"/api/games/{of ?? game}/launches/{launch}/report", body);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        var crash = new { type = "TypeError", file = "js/game.js", line = 12, column = 4 };
        var first = await Start("player-1");
        await Report(player, first, new { source = "explore", device = "phone", loadMilliseconds = 900, seconds = 0 });
        // The totals so far: the first load time and source stay, the longest time counts.
        await Report(player, first, new { source = "link", loadMilliseconds = 5_000, seconds = 90, errors = new[] { crash } });
        await Report(player, first, new { seconds = 60 });
        var guest = await Start(null);
        await Report(anonymous, guest, new
        {
            source = "news.example.com", device = "computer", loadMilliseconds = 2_100, seconds = 30,
            // A class of the game's own is an Error, and only files of the build count.
            errors = new[] { crash, new { type = "Hello", file = "js/game.js", line = 0, column = 0 }, crash with { file = "nope.js" } }
        });
        await Start("player-1", old);
        // Not counted: somebody else's play, a play of another game, and a publisher's preview.
        await Report(other, first, new { seconds = 9_000 });
        await Report(anonymous, first, new { seconds = 9_000 });
        await Report(player, first, new { seconds = 9_000 }, Guid.NewGuid());
        await Report(publisher, await Start("pub-1", preview: true), new { seconds = 9_000 });

        var stats = (await publisher.GetFromJsonAsync<GamePlayStatsView>($"/api/workspaces/{workspace}/games/{game}/stats"))!;
        Assert.Equal((3, new LoadTimeView(2, 1_500, 1_980), new PlayTimeView(2, 60, 120)), (stats.Plays, stats.LoadTime, stats.PlayTime));
        Assert.Equal([new(null, 1), new("explore", 1), new("news.example.com", 1)], stats.Sources);
        Assert.Equal([new(null, 1), new("computer", 1), new("phone", 1)], stats.Devices);
        Assert.Equal([(release, "1.4.0", 2, 60, 1_500, 2), (old, null, 1, null, null, 0)], stats.Releases.Select(r =>
            (r.ReleaseId, r.Version, r.Plays, r.MedianSeconds, r.MedianLoadMilliseconds, r.PlaysWithErrors)));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Assert.Equal([new ErrorPlays(release, "TypeError", "js/game.js", 12, 4, 2, today),
            new ErrorPlays(release, "Error", "js/game.js", 0, 0, 1, today)], stats.Errors);

        // One play has up to ten errors, whatever it sends.
        for (var batch = 0; batch < 3; batch++)
            await Report(player, first, new { errors = Enumerable.Range(batch * 6, 6).Select(i => crash with { line = 100 + i }) });
        Assert.Equal(10, (await db.GamePlays.AsNoTracking().SingleAsync(p => p.LaunchId == first)).Errors);

        // When the session is over, so is its play.
        await db.GameLaunches.Where(l => l.Id == guest).ExecuteDeleteAsync();
        await Report(anonymous, guest, new { seconds = 9_000 });
        Assert.Equal(30, (await db.GamePlays.AsNoTracking().SingleAsync(p => p.LaunchId == guest)).Seconds);
    }

    /// <summary>The time on the screen and script errors are recorded for games and stories, and for nothing else.</summary>
    [PostgresFact]
    public async Task Only_games_and_stories_have_their_time_and_errors_recorded()
    {
        await using var people = await TeamPeople.CreateAsync();
        await using var db = people.Db();
        var store = new PlayStatsStore(db, NullLogger<PlayStatsStore>.Instance);
        foreach (var (action, category, recorded) in new[]
        {
            ("play", "game", true), ("read", "story", true), ("read", "poem", false), ("view", "graphic", false),
            ("listen", "music", false), ("explore", "film", false)
        })
        {
            var game = await PlayableGames.SeedAsync(db, "ws_plays", GameAudience.Public,
                profile: new(action, [category], [], [], []));
            var release = await db.GameReleases.Where(r => r.GameId == game).Select(r => r.Id).SingleAsync();
            var play = Play(game, null, DateTimeOffset.UtcNow) with { ReleaseId = release };
            db.GameLaunches.Add(new GameLaunchRecord
            {
                Id = play.LaunchId, GameId = game, ReleaseId = release, TicketHash = play.LaunchId.ToString("N").PadRight(64, '0'),
                TicketExpiresAt = play.At, RedeemedAt = play.At, SessionExpiresAt = play.At.AddHours(2)
            });
            await db.SaveChangesAsync();
            await store.RecordAsync(play);

            await store.ReportAsync(new ReportPlayCommand(null, game, play.LaunchId, "link", "phone", 900, 60,
                [new ScriptError("TypeError", "index.html", 1, 1)]), CancellationToken.None);

            var kept = await db.GamePlays.AsNoTracking().SingleAsync(p => p.LaunchId == play.LaunchId);
            Assert.Equal(("link", "phone", 900), (kept.Source, kept.Device, kept.LoadMilliseconds));
            Assert.Equal(recorded ? (60, 1) : (null, 0), ((int?)kept.Seconds, kept.Errors));
            Assert.Equal(recorded, await db.GameErrors.AnyAsync(e => e.GameId == game));
        }
    }

    [PostgresFact]
    public async Task Refuses_a_report_that_the_player_page_never_sends()
    {
        await using var people = await TeamPeople.CreateAsync();
        var client = people.Anonymous();
        var fine = new { type = "Error", file = "index.html", line = 1, column = 1 };
        foreach (var body in new object[]
        {
            new { source = "Somewhere nice" }, new { source = "localhost" }, new { source = "https://example.com" },
            new { device = "fridge" }, new { loadMilliseconds = -1 }, new { loadMilliseconds = 600_001 },
            new { seconds = -1 }, new { seconds = 43_201 }, new { errors = Enumerable.Repeat(fine, 11) },
            new { errors = new[] { fine with { file = "" } } }, new { errors = new[] { fine with { line = -1 } } }
        })
            await TeamPeople.AssertProblemAsync(
                await client.PostAsJsonAsync($"/api/games/{Guid.NewGuid()}/launches/{Guid.NewGuid()}/report", body),
                HttpStatusCode.BadRequest, "invalid-request");
    }

    private static StartedPlay Play(Guid game, string? subject, DateTimeOffset at) =>
        new(Guid.NewGuid(), game, Guid.NewGuid(), subject, at);
}
