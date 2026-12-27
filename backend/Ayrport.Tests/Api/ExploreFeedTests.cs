using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Jagveer.Platform.Contracts;
using Ayrport.Application.Gamelets;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>Poems, graphics and tracks in the feed of Explore.</summary>
public sealed class ExploreFeedTests
{
    private static Task<TeamPeople> PeopleAsync() => TeamPeople.CreateAsync((connection, subject, claims) =>
        new AyrportApiFactory(new()
        {
            ["ConnectionStrings:Database"] = connection, ["Catalog:EnabledKinds:0"] = "game",
            ["Catalog:EnabledKinds:1"] = "poem", ["Catalog:EnabledKinds:2"] = "image", ["Catalog:EnabledKinds:3"] = "track"
        }, configure: builder => builder.UseTestSubject(subject, claims)));

    private static EditionInput Words(string? text = null) =>
        new() { Author = "A", Language = "en", Text = text, Excerpt = text?.Split('\n')[0] };

    /// <summary>A graphic of two pictures, the second of them its cover.</summary>
    private static async Task<(Guid Id, Guid Cover)> GraphicAsync(AyrportDbContext db, string workspace)
    {
        var (first, cover) = (Guid.NewGuid(), Guid.NewGuid());
        var id = await PlayableGames.WorkAsync(db, workspace, GameAudience.Public, "image", "Harbor", NativeEdition.Create(
            Words() with { MediaIds = [first, cover], CoverIndex = 1 },
            [new(first, "Dawn", null), new(cover, "The harbor at dusk", "Dusk")]));
        foreach (var picture in new[] { first, cover })
        {
            db.GameMedia.Add(new GameMediaRecord
            {
                Id = picture, GameId = id, Kind = GameMediaKind.Screenshot, AltText = "Changed in Studio since",
                Status = GameMediaStatus.Ready, SourceFormat = ImageFormat.Png, SourceSha256 = new string('c', 64),
                CreatedBySubject = "maker", CreatedAt = DateTimeOffset.UtcNow
            });
            foreach (var name in new[] { "thumb", "w640" })
                db.GameMediaRenditions.Add(new GameMediaRenditionRecord
                {
                    MediaId = picture, Name = name, Width = 640, Height = 360, Bytes = 100, Sha256 = new string('d', 64)
                });
        }
        await db.SaveChangesAsync();
        return (id, cover);
    }

    [PostgresFact]
    public async Task Every_kind_is_in_the_feed_unless_the_person_leaves_it_out()
    {
        await using var people = await PeopleAsync();
        using var guest = people.Anonymous();
        using var reader = people.As("reader");
        var workspace = people.Accounts.Team("makers", "maker");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var poem = await PlayableGames.PoemAsync(db, workspace, GameAudience.Public, "Tides", Words("The sea\nturns."));
        var (graphic, cover) = await GraphicAsync(db, workspace);
        var track = await PlayableGames.WorkAsync(db, workspace, GameAudience.Public, "track", "Swell", NativeEdition.Create(
            Words() with { AudioId = Guid.NewGuid(), ClipAudioId = Guid.NewGuid(), Lyrics = "Words of the song" }, [],
            (185, [1, 2, 3]), (20, 30)));
        await PlayableGames.PoemAsync(db, workspace, GameAudience.Private, "Draft", Words("Not yet"));
        db.GameLikes.Add(new GameLikeRecord { GameId = poem, Subject = "reader", CreatedAt = DateTimeOffset.UtcNow });
        await db.KnowAsync("ws_reader", "reader");
        await db.SaveChangesAsync();

        async Task<IReadOnlyList<ExploreCard>> Feed(string query = "", HttpClient? client = null) =>
            (await (client ?? guest).GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore" + query))!.Items;
        var feed = await Feed();
        Assert.Equivalent(new[] { poem, graphic, track }, feed.Select(c => c.GameId), strict: true);
        Assert.All(feed, card => Assert.Equal((null, null, "A", false, false),
            (card.GameletId, card.Entry, card.Author, card.DiscussionEnabled, card.Completed)));
        // The words of a work come from its own address, which counts them as delivered.
        var sent = await guest.GetStringAsync("/api/explore");
        Assert.DoesNotContain("turns", sent);
        Assert.DoesNotContain("Words of the song", sent);

        var picture = feed.Single(c => c.GameId == graphic);
        Assert.Equal(("image", "The harbor at dusk", "Dusk", 0),
            (picture.Kind, picture.Cover!.AltText, picture.Cover.Caption, picture.DurationSeconds));
        Assert.Equal($"/api/works/{graphic}/images/{cover}/w640?releaseId={picture.RevisionId}",
            Assert.Single(picture.Cover.Renditions).Value.Url);
        Assert.Equal(("track", 30), feed.Where(c => c.GameId == track).Select(c => (c.Kind, c.DurationSeconds)).Single());
        Assert.True((await Feed(client: reader)).Single(c => c.GameId == poem).Liked);

        // What a title's page stands on is with each of its cards.
        await db.Games.Where(g => g.Id == track).ExecuteUpdateAsync(s => s.SetProperty(g => g.LiveColor, "#19b8ac"));
        Assert.Equal([(track, "#19b8ac")], (await Feed()).Where(c => c.Color is not null).Select(c => (c.GameId, c.Color!)));
        var cards = (await guest.GetFromJsonAsync<ListPage<WorkCard>>("/api/works"))!.Items;
        Assert.Equal([(track, "#19b8ac")], cards.Where(c => c.Color is not null).Select(c => (c.Id, c.Color!)));
        Assert.Contains("\"color\":\"#19b8ac\"", await guest.GetStringAsync($"/api/works/{track}"));

        Assert.Equal([poem], (await Feed("?kinds=poem")).Select(c => c.GameId));
        Assert.Equivalent(new[] { poem, track }, (await Feed("?kinds=track,poem,story")).Select(c => c.GameId), strict: true);
        // One title alone, for the address that comes back to its card.
        Assert.Equal(poem, Assert.Single((await guest.GetFromJsonAsync<ExploreCard[]>($"/api/works/{poem}/cards"))!).GameId);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/games/{poem}/gamelets")).StatusCode);

        // What visitors can't find, the feed doesn't show either.
        await db.Games.Where(g => g.Id == poem).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        await db.Games.Where(g => g.Id == graphic).ExecuteUpdateAsync(s => s.SetProperty(g => g.LiveSuitability, "mature"));
        Assert.Equal([track], (await Feed()).Select(c => c.GameId));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/works/{poem}/cards")).StatusCode);
        var asks = Assert.Single((await guest.GetFromJsonAsync<ExploreCard[]>($"/api/works/{graphic}/cards"))!);
        Assert.Equal((true, null, null), (asks.RequiresAcknowledgement, asks.Cover, asks.Author));
        people.Accounts.Publishing(workspace, p => p with { Suspended = true });
        Assert.Empty(await Feed());
    }

    [PostgresFact]
    public async Task A_kind_with_many_titles_leaves_turns_to_the_others()
    {
        await using var people = await PeopleAsync();
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("makers", "maker");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        for (var n = 0; n < 12; n++)
            await PlayableGames.WorkAsync(db, workspace, GameAudience.Public, "track", $"Swell {n}", NativeEdition.Create(
                Words() with { AudioId = Guid.NewGuid() }, [], (185, [1]), null));
        for (var n = 0; n < 2; n++) await PlayableGames.PoemAsync(db, workspace, GameAudience.Public, $"Tides {n}", Words("The sea"));
        await GraphicAsync(db, workspace);

        var kinds = new List<string>();
        var seen = new HashSet<Guid>();
        string? cursor = null;
        do
        {
            var page = (await guest.GetFromJsonAsync<JsonElement>("/api/explore?limit=4" + (cursor is null ? "" : "&cursor=" + cursor)));
            foreach (var card in page.GetProperty("items").EnumerateArray())
            {
                kinds.Add(card.GetProperty("kind").GetString()!);
                Assert.True(seen.Add(card.GetProperty("gameId").GetGuid()));
            }
            cursor = page.GetProperty("nextCursor").GetString();
        } while (cursor is not null);
        Assert.Equal(15, kinds.Count);
        Assert.Equal(["image", "poem", "track"], kinds.Take(3).Order());
        Assert.Equal(["poem", "track"], kinds.Skip(3).Take(2).Order());
        Assert.All(kinds.Skip(5), kind => Assert.Equal("track", kind));
    }
}
