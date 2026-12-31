using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Accounts;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

/// <summary>
/// The public catalog walks its candidates in order, continuing after the last title shown: every page is exactly the
/// right slice of the eligible games (with ties in their week's plays and publication time, and ineligible games in
/// between), and costs the same wherever it is. Each sort orders by its own key.
/// </summary>
public sealed class CatalogPagingPostgresTests
{
    private static readonly string PlayManifest = new ArtifactProfile("play", ["game"], [], [], []).ToJson();

    [PostgresFact]
    public async Task Every_page_is_the_right_slice_of_eligible_games_and_costs_the_same()
    {
        var server = PostgresFactAttribute.ServerConnectionString;
        await using var database = await TemporaryDatabase.CreateAsync(server);
        await using var db = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options);
        await db.Database.MigrateAsync();

        var now = DateTimeOffset.UtcNow;
        var accounts = new TestAccounts();
        foreach (var (id, paidThrough) in new[] { ("ws_on", now.AddYears(1)), ("ws_lapsed", now.AddDays(-1)) })
        {
            accounts.Add(id, id, id);
            accounts.Publish(id, paidThrough);
            await db.KnowAsync(id);
        }
        var eligible = new List<(DateTimeOffset UpdatedAt, Guid Id)>();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        for (var n = 0; n < 700; n++)
        {
            // Three games share each publication time and five scores repeat, so the order needs both tiebreaks.
            var updatedAt = now.AddMinutes(-(n / 3));
            var lapsed = n % 7 == 3;
            var hidden = n % 11 == 5;
            var unvalidated = n % 13 == 8;
            var missingManifest = n % 17 == 4;
            var id = Guid.NewGuid();
            var release = Guid.NewGuid();
            db.Games.Add(new GameRecord
            {
                Id = id, WorkspaceId = lapsed ? "ws_lapsed" : "ws_on", Slug = "paging-" + n, Title = "Game " + n,
                Description = "", Audience = GameAudience.Public, IsPublished = true,
                HiddenAt = hidden ? now : null, ActiveReleaseId = release, CreatedAt = now, UpdatedAt = updatedAt,
                FirstPublishedAt = updatedAt
            });
            if (n % 5 > 0)
                db.GamePlayDays.Add(new GamePlayDayRecord { GameId = id, Day = today, Plays = n % 5 });
            db.GameReleases.Add(new GameReleaseRecord
            {
                Id = release, GameId = id, Sha256 = new string('a', 64), StorageKey = "r", IsValidated = !unvalidated,
                CreatedAt = now, ValidatedAt = now, ArtifactJson = missingManifest ? null : PlayManifest
            });
            if (!lapsed && !hidden && !unvalidated && !missingManifest)
                eligible.Add((updatedAt, id));
        }
        // A private game and an unpublished one never appear.
        db.Games.Add(new GameRecord
        {
            Id = Guid.NewGuid(), WorkspaceId = "ws_on", Slug = "paging-private", Title = "Private", Description = "",
            Audience = GameAudience.Private, IsPublished = true, CreatedAt = now, UpdatedAt = now.AddDays(1)
        });
        await db.SaveChangesAsync();
        // Popular this week: anonymous plays (under the cap here), then newest first. The database keeps
        // microseconds and orders ids its own way; order as it does.
        var expected = await db.Games.AsNoTracking().Where(g => eligible.Select(e => e.Id).Contains(g.Id))
            .OrderByDescending(g => db.GamePlayDays.Where(d => d.GameId == g.Id).Sum(d => d.Plays))
            .ThenByDescending(g => g.FirstPublishedAt).ThenByDescending(g => g.Id).Select(g => g.Id).ToListAsync();
        Assert.Equal(eligible.Count, expected.Count);

        var repository = new CountingGames(new GameRepository(db, db.People(), ExampleLabels.Catalog, new(() => false)));
        var catalog = new GameCatalogService(repository, accounts, new Makers(db.People()), TimeProvider.System,
            new NoDownloads());
        async Task<List<Guid>> Walk(CatalogSearch? search = null)
        {
            var walked = new List<Guid>();
            string? cursor = null;
            do
            {
                repository.Calls = 0;
                var page = await catalog.PageAsync(null, CatalogCursor.Parse(cursor), search);
                Assert.Equal(1, repository.Calls);
                // Full pages, and a last one that takes in a short rest.
                if (page.NextCursor is null)
                    Assert.InRange(page.Items.Count, 0, GameCatalogService.PageSize + GameCatalogService.MaxRest);
                else Assert.Equal(GameCatalogService.PageSize, page.Items.Count);
                walked.AddRange(page.Items.Select(g => g.Access.Id));
                cursor = page.NextCursor;
            } while (cursor is not null);
            return walked;
        }
        Assert.Equal(expected, await Walk());

        // A search keeps the catalog's eligibility: every word, in any case, in the title or description. The titles
        // most like the words come first.
        var titles = await db.Games.AsNoTracking().ToDictionaryAsync(g => g.Id, g => g.Title);
        var searched = await Walk(Search("  GAME   12 "));
        Assert.Equal(expected.Where(id => titles[id].Contains("12")).Order(), searched.Order());
        Assert.Equal("12", titles[searched[0]].Split(' ')[^1]);
        Assert.Empty((await catalog.PageAsync(null, search: Search("game nothing-like-this"))).Items);

        // LIKE's wildcards are literal characters in a search.
        var wild = Guid.NewGuid();
        var wildRelease = Guid.NewGuid();
        db.Games.Add(new GameRecord
        {
            Id = wild, WorkspaceId = "ws_on", Slug = "paging-wild", Title = "Half Pipe",
            Description = "Win 50% of_races.", Audience = GameAudience.Public, IsPublished = true,
            ActiveReleaseId = wildRelease, CreatedAt = now, UpdatedAt = now, Labels = ["genre:racing", "style:3d"]
        });
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = wildRelease, GameId = wild, Sha256 = new string('a', 64), StorageKey = "r", IsValidated = true,
            CreatedAt = now, ValidatedAt = now, ArtifactJson = PlayManifest
        });
        await db.SaveChangesAsync();
        foreach (var query in new[] { "%", "_", "50%", "of_races", "half PIPE" })
            Assert.Equal([wild], (await catalog.PageAsync(null, search: Search(query))).Items.Select(g => g.Access.Id));
        Assert.Empty((await catalog.PageAsync(null, search: Search("5_%"))).Items);

        // A label narrows the catalog, alone or with words.
        Assert.Equal([wild], (await catalog.PageAsync(null, search: Search("", "genre:racing"))).Items.Select(g => g.Access.Id));
        Assert.Equal(["genre:racing", "style:3d"], (await catalog.PageAsync(null, search: Search("half", "style:3d"))).Items
            .Single().Labels);
        Assert.Empty((await catalog.PageAsync(null, search: Search("half", "genre:puzzle"))).Items);
        Assert.Empty((await catalog.PageAsync(null, search: Search("game 12", "genre:racing"))).Items);
    }

    [PostgresFact]
    public async Task Each_sort_orders_by_its_key_and_the_filters_narrow_it()
    {
        var server = PostgresFactAttribute.ServerConnectionString;
        await using var database = await TemporaryDatabase.CreateAsync(server);
        await using var db = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options);
        await db.Database.MigrateAsync();
        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var accounts = new TestAccounts();
        accounts.Add("ws_on", "on", "On");
        accounts.Publish("ws_on", now.AddYears(1));
        await db.KnowAsync("ws_on");
        Guid Game(string title, int publishedDaysAgo, int releasedHoursAgo, string[] labels, bool mobile = false)
        {
            var id = Guid.NewGuid();
            var release = Guid.NewGuid();
            db.Games.Add(new GameRecord
            {
                Id = id, WorkspaceId = "ws_on", Slug = title.ToLowerInvariant(), Title = title, Description = "",
                Audience = GameAudience.Public, IsPublished = true, ActiveReleaseId = release, Labels = labels,
                MobileFriendly = mobile, CreatedAt = now.AddDays(-30), UpdatedAt = now,
                FirstPublishedAt = now.AddDays(-publishedDaysAgo)
            });
            db.GameReleases.Add(new GameReleaseRecord
            {
                Id = release, GameId = id, Sha256 = new string('a', 64), StorageKey = "r", IsValidated = true,
                CreatedAt = now.AddDays(-30), ValidatedAt = now.AddHours(-releasedHoursAgo), ArtifactJson = PlayManifest
            });
            return id;
        }
        var a = Game("A", 3, 0, ["genre:puzzle"]);
        var b = Game("B", 1, 2, ["genre:puzzle"], mobile: true);
        var c = Game("C", 2, 1, ["genre:racing"]);
        var d = Game("D", 0, 3, []);
        // A: two players this week (a third played eight days ago, outside it). B: 70 anonymous plays, counted as 50.
        // C: one player and 3 anonymous plays this week, and 100 plays ten days ago.
        foreach (var (game, day, subject) in new[]
                 {
                     (a, today, "p1"), (a, today.AddDays(-3), "p2"), (a, today.AddDays(-6), "p1"),
                     (a, today.AddDays(-8), "p3"), (c, today, "p1")
                 })
            db.GameDayPlayers.Add(new GameDayPlayerRecord { GameId = game, Day = day, SubjectHash = subject });
        db.GamePlayDays.AddRange(
            new GamePlayDayRecord { GameId = a, Day = today, Plays = 2, SignedInPlays = 2, Players = 2 },
            new GamePlayDayRecord { GameId = b, Day = today.AddDays(-1), Plays = 70 },
            new GamePlayDayRecord { GameId = c, Day = today, Plays = 4, SignedInPlays = 1, Players = 1 },
            new GamePlayDayRecord { GameId = c, Day = today.AddDays(-10), Plays = 100 });
        db.GameLikes.AddRange(
            new GameLikeRecord { GameId = c, Subject = "p1", CreatedAt = now },
            new GameLikeRecord { GameId = c, Subject = "p2", CreatedAt = now },
            new GameLikeRecord { GameId = a, Subject = "p1", CreatedAt = now });
        await db.SaveChangesAsync();
        var catalog = new GameCatalogService(new GameRepository(db, db.People(), ExampleLabels.Catalog, new(() => false)), accounts,
            new Makers(db.People()), new FixedClock(now));

        async Task<List<Guid>> List(string? sort, CatalogSearch? search = null, int count = 24) =>
            (await catalog.ListAsync(null, count, search: search, sort: sort)).Select(c => c.Game.Access.Id).ToList();
        Assert.Equal([b, c, a, d], await List(null));
        Assert.Equal([b, c, a, d], await List(CatalogSorts.Popular));
        Assert.Equal([d, b, c, a], await List(CatalogSorts.New));
        Assert.Equal([a, c, b, d], await List(CatalogSorts.Updated));
        Assert.Equal([c, a, d, b], await List(CatalogSorts.Top));
        Assert.Equal([b], await List(CatalogSorts.Top, new CatalogSearch([], MobileFriendly: true)));
        Assert.Equal([b], await List(null, new CatalogSearch([], Similar: new CatalogSimilar(a, new LabelFilter(["genre:puzzle"])))));
        Assert.Equal([c, a], await List(null, new CatalogSearch([], Similar: new CatalogSimilar(b, new LabelFilter(["genre:puzzle", "genre:racing"])))));
        Assert.Equal([b], await List(null, count: 1));

        var counts = await new GameLikesStore(db).CountAsync([a, b, c, d]);
        Assert.Equal((2L, 1), (counts[a].Plays, counts[a].Likes));
        Assert.Equal((104L, 2), (counts[c].Plays, counts[c].Likes));
        Assert.Equal(GameCounts.None, counts[d]);
    }

    [PostgresFact]
    public async Task A_search_finds_the_words_people_use_and_forgives_a_typing_mistake()
    {
        var server = PostgresFactAttribute.ServerConnectionString;
        await using var database = await TemporaryDatabase.CreateAsync(server);
        await using var db = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options);
        await db.Database.MigrateAsync();
        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var accounts = new TestAccounts();
        accounts.Add("ws_on", "on", "On");
        accounts.Publish("ws_on", now.AddYears(1));
        await db.KnowAsync("ws_on", handle: "nightly", name: "Night Owls");
        void Game(string title, string[] labels, string[] tags, string[] devices,
            string description = "")
        {
            var release = new GameReleaseRecord
            {
                Id = Guid.NewGuid(), GameId = Guid.NewGuid(), Sha256 = new string('a', 64), StorageKey = "r",
                IsValidated = true, CreatedAt = now, ArtifactJson = PlayManifest
            };
            db.Games.Add(new GameRecord
            {
                Id = release.GameId, WorkspaceId = "ws_on", Slug = title.ToLowerInvariant().Replace(' ', '-'),
                Title = title, Description = description, Audience = GameAudience.Public, IsPublished = true,
                ActiveReleaseId = release.Id, Labels = labels, Tags = tags, InputDevices = devices,
                CreatedAt = now, UpdatedAt = now, FirstPublishedAt = now
            });
            db.GameReleases.Add(release);
        }
        Game("Moonstack", ["genre:puzzle", "genre:retired"], ["tetris", "falling blocks"], ["keyboard", "gamepad"]);
        Game("Latchline", ["genre:role-playing", "style:2d", "multiplayer:false"], [], ["keyboard"], "Beat the moonlight.");
        Game("Harbor Chess", ["genre:strategy", "multiplayer:true"], ["chess"], ["mouse"]);
        await db.SaveChangesAsync();
        var catalog = new GameCatalogService(new GameRepository(db, db.People(), ExampleLabels.Catalog, new(() => false)), accounts, new Makers(db.People()), new FixedClock(now));

        async Task<string> Found(CatalogSearch search) =>
            string.Join(", ", (await catalog.PageAsync(null, search: search)).Items.Select(g => g.Title).Order());
        Assert.Equal("Moonstack", await Found(Search("tetris")));
        Assert.Equal("Moonstack", await Found(Search("falling blocks")));
        Assert.Equal("Latchline", await Found(Search("role playing games")));
        // The names and other words of a label, as the operator set them.
        Assert.Equal("Harbor Chess", await Found(Search("multiplayer")));
        Assert.Equal("Latchline", await Found(Search("rpg")));
        Assert.Equal("", await Found(Search("retired")));
        Assert.Equal("", await Found(Search("stratgey")));
        Assert.Equal("Harbor Chess", await Found(Search("stratgey") with { Close = true }));
        Assert.Equal("Moonstack", await Found(Search("controller")));
        Assert.Equal("Harbor Chess, Latchline, Moonstack", await Found(Search("night owls")));
        Assert.Equal("Harbor Chess, Latchline, Moonstack", await Found(Search("@nightly")));
        Assert.Equal("Harbor Chess", await Found(Search("", "multiplayer:true")));
        // A title that doesn't say counts as no.
        Assert.Equal("Latchline, Moonstack", await Found(Search("", "multiplayer:false")));
        Assert.Equal("Harbor Chess, Latchline, Moonstack", await Found(Search("", "multiplayer:true", "multiplayer:false")));
        // One label of each type named.
        Assert.Equal("Latchline, Moonstack", await Found(Search("", "genre:role-playing", "genre:puzzle")));
        Assert.Equal("Latchline", await Found(Search("", "genre:role-playing", "genre:strategy", "multiplayer:false")));
        Assert.Equal("Moonstack", await Found(new CatalogSearch([], Controller: true)));
        // The titles most like the words come before those that only mention them.
        Assert.Equal(["Moonstack", "Latchline"], (await catalog.PageAsync(null, search: Search("moon"))).Items.Select(g => g.Title));

        Assert.Equal("", await Found(Search("tetirs")));
        Assert.Equal("Moonstack", await Found(Search("tetirs") with { Close = true }));
        Assert.Equal("Moonstack", await Found(Search("moonstak") with { Close = true }));
        Assert.Equal("Latchline", await Found(Search("latchlien") with { Close = true }));
        Assert.Equal("", await Found(Search("zeppelin") with { Close = true }));
    }

    private static CatalogSearch Search(string query, params string[] labels) =>
        new(CatalogSearch.WordsOf(query), ExampleLabels.Catalog.Labels.Filter("game", labels));

    [Theory]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    [InlineData(" Moon  stack ", "Moon|stack")]
    [InlineData("moon MOON Stack", "moon|Stack")]
    [InlineData("a b c d e f g", "a|b|c|d|e")]
    public void A_search_is_its_distinct_words(string? query, string words) =>
        Assert.Equal(words, string.Join('|', CatalogSearch.WordsOf(query)));

    private sealed class CountingGames(IGameRepository inner) : IGameRepository
    {
        public int Calls { get; set; }

        public Task<GameDetails?> GetAsync(Guid gameId, CancellationToken cancellationToken = default,
            bool current = false) =>
            inner.GetAsync(gameId, cancellationToken, current);

        public Task<IReadOnlyList<CatalogCandidate>> ListCatalogCandidatesAsync(string? viewer, CatalogOrder order,
            CatalogCursor? after, int take, CatalogSearch? search = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return inner.ListCatalogCandidatesAsync(viewer, order, after, take, search, cancellationToken);
        }

        public Task<GameReleaseNotes?> GetActiveReleaseNotesAsync(Guid gameId,
            CancellationToken cancellationToken = default) =>
            inner.GetActiveReleaseNotesAsync(gameId, cancellationToken);
    }
}
