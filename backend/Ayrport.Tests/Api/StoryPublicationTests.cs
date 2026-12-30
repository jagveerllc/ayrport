using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using Ayrport.Application.Common;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Api;

public sealed class StoryPublicationTests
{
    private static StoryMetadata Work => new()
    {
        Author = "Rosa Álvarez", Language = "es", Minutes = 7,
        Narrated = true, Credits = "Ink and color",
        Accessibility = ["Reduced motion", "Captions"]
    };

    [Fact]
    public void Stories_have_bounded_metadata()
    {
        Assert.True(PublicationKinds.Valid("game", null));
        Assert.True(PublicationKinds.Valid("story", Work));
        Assert.False(PublicationKinds.Valid("game", Work));
        Assert.False(PublicationKinds.Valid("story", null));
        Assert.False(PublicationKinds.Valid("video", Work));
        foreach (var bad in new[]
        {
            Work with { Minutes = 0 }, Work with { Minutes = 1441 }, Work with { Author = " " },
            Work with { Author = new string('q', 161) }, Work with { Language = "es/%?" },
            Work with { Credits = new string('r', 2001) },
            Work with { Accessibility = ["Captions", "CAPTIONS"] },
            Work with { Accessibility = [null!] }
        }) Assert.False(PublicationKinds.Valid("story", bad));
    }

    [Fact]
    public void A_title_is_for_everyone_or_says_what_its_mature_themes_are()
    {
        Assert.True(ContentRating.Everyone.IsValid());
        Assert.Null(ContentRating.Everyone.NoticeVersion());
        Assert.True(new ContentRating("general", "Flashing lights").IsValid());
        Assert.True(new ContentRating("mature", "Family bereavement").IsValid());
        Assert.NotEqual(new ContentRating("mature", "Family bereavement").NoticeVersion(),
            new ContentRating("mature", "Storm at sea").NoticeVersion());
        foreach (var bad in new ContentRating[]
        {
            new("adult-only", "Blood"), new(null!, ""), new("general", null!), new("mature", ""), new("mature", " "),
            new("mature", new string('s', 501)), new("general", "Bell \a")
        }) Assert.False(bad.IsValid());
    }

    [PostgresFact]
    public async Task Story_only_allows_shared_studio_routes_but_hides_existing_games_and_refuses_new_ones()
    {
        await using var people = await TeamPeople.CreateAsync((connection, subject, claims) =>
            new AyrportApiFactory(new()
            {
                ["ConnectionStrings:Database"] = connection,
                ["Catalog:EnabledKinds:0"] = "story"
            }, configure: builder => builder.UseTestSubject(subject, claims)));
        using var editor = people.As("owner");
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("story-only", "owner");
        var studio = $"/api/workspaces/{workspace}/games";
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var story = await Seed(db, workspace, Work);
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);

        Assert.Equal(story, Assert.Single((await guest.GetFromJsonAsync<ListPage<GameCardView>>("/api/stories"))!.Items).Id);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync($"/api/stories/{story}")).StatusCode);
        Assert.Empty((await guest.GetFromJsonAsync<ListPage<GameCardView>>("/api/games"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/games/{game}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsync($"/api/games/{game}/launch", null)).StatusCode);
        Assert.Equal(story, Assert.Single((await editor.GetFromJsonAsync<ListPage<JsonElement>>(studio))!.Items)
            .GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync($"{studio}/{story}")).StatusCode);
        foreach (var path in new[] { "", "/releases", "/stats", "/media", "/boards", "/achievements", "/gamelets", "/people" })
            Assert.Equal(HttpStatusCode.NotFound, (await editor.GetAsync($"{studio}/{game}{path}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await editor.PutAsJsonAsync($"{studio}/{game}",
            new { title = "Spoof", description = "", kind = "story", story = Work })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await editor.PostAsJsonAsync(studio,
            new { slug = "no", title = "Game" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await editor.PostAsJsonAsync(studio,
            new { slug = "yes", title = "Story", kind = "story", story = Work })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await editor.PutAsJsonAsync($"{studio}/{game}/publication",
            new { published = false })).StatusCode);
        Assert.False(await db.Games.AnyAsync(g => g.Id == game && g.IsPublished));
        Assert.Equal(3, await db.Games.CountAsync());
    }

    [PostgresFact]
    public async Task A_name_is_enough_to_start_a_story()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var editor = people.As("owner");
        var workspace = people.Accounts.Team("story-starter", "owner");
        people.Accounts.Publish(workspace);
        var path = $"/api/workspaces/{workspace}/games";
        // A second one of the same name is another title.
        foreach (var slug in new[] { "the-tide", "the-tide-2" })
        {
            var started = await (await editor.PostAsJsonAsync(path, new { title = "The tide!", kind = "story" })).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(slug, started.GetProperty("slug").GetString());
            var story = started.GetProperty("story");
            Assert.Equal(("en", 5), (story.GetProperty("language").GetString(), story.GetProperty("minutes").GetInt32()));
            Assert.NotEqual("", story.GetProperty("author").GetString());
        }
        await TeamPeople.AssertProblemAsync(await editor.PostAsJsonAsync(path, new { title = "The tide", slug = "the-tide", kind = "story" }),
            HttpStatusCode.Conflict, "game-slug-conflict");
    }

    [PostgresFact]
    public async Task Creation_and_publication_share_eligibility_limits_and_concurrency_but_catalogs_stay_separate()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var editor = people.As("owner");
        using var visitor = people.Anonymous();
        var workspace = people.Accounts.Team("story-publisher", "owner");
        var path = $"/api/workspaces/{workspace}/games";
        static Dictionary<string, object> Labels(string style) => new() { ["audience-participation"] = true, ["style"] = style };
        var body = new
        {
            slug = "minute", kind = "story", title = "Minute", description = "A village bell.", story = Work, labels = Labels("animated")
        };
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        await TeamPeople.AssertProblemAsync(await editor.PostAsJsonAsync(path, body with { kind = "game" }),
            HttpStatusCode.BadRequest, "invalid-request");
        await TeamPeople.AssertProblemAsync(await editor.PostAsJsonAsync(path, body with { labels = Labels("oil") }),
            HttpStatusCode.BadRequest, "invalid-labels");
        var response = await editor.PostAsJsonAsync(path, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var url = $"{path}/{id}";
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/stories/{id}")).StatusCode);
        var release = Guid.NewGuid();
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = release, GameId = id, Sha256 = new string('f', 64), StorageKey = "releases/test",
            IsValidated = true, CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        await db.Games.Where(g => g.Id == id).ExecuteUpdateAsync(q => q.SetProperty(g => g.ActiveReleaseId, release));
        Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync($"/api/stories/{id}?preview=true")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/stories/{id}?preview=true")).StatusCode);
        var before = await editor.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal("""{"style":"animated","audience-participation":true}""", before.GetProperty("labels").GetRawText());
        var update = new
        {
            body.title, body.description, audience = "Public", kind = "story", story = Work with { Minutes = 8 },
            labels = Labels("motion-comic"), stateToken = before.GetProperty("stateToken").GetString()
        };
        await TeamPeople.AssertProblemAsync(await editor.PutAsJsonAsync(url, update with { kind = "game" }),
            HttpStatusCode.BadRequest, "invalid-request");
        var refused = await editor.PutAsJsonAsync(url, update with { labels = Labels("oil") });
        Assert.Contains("“style:oil” isn't a story label here. Use style:illustrated, style:animated, style:motion-comic.",
            (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString());
        await TeamPeople.AssertProblemAsync(refused, HttpStatusCode.BadRequest, "invalid-labels");
        var edited = await editor.PutAsJsonAsync(url, update);
        Assert.True(edited.IsSuccessStatusCode, await edited.Content.ReadAsStringAsync());
        await TeamPeople.AssertProblemAsync(await editor.PutAsJsonAsync(url, update),
            HttpStatusCode.Conflict, "game-conflict");
        var row = await db.Games.AsNoTracking().SingleAsync(g => g.Id == id);
        Assert.Equal(8, row.LiveStory?.Minutes);
        var publish = await editor.PutAsJsonAsync(url + "/publication", PublicationBody.For(row));
        Assert.True(publish.IsSuccessStatusCode, await publish.Content.ReadAsStringAsync());
        Assert.Equal("story", (await editor.GetFromJsonAsync<JsonElement>(url)).GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/games/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/stories/{game}")).StatusCode);
        Assert.Equal(game, Assert.Single((await visitor.GetFromJsonAsync<ListPage<GameCardView>>("/api/games"))!.Items).Id);
        var filter = "/api/stories?q=Rosa%20Bell&label=style:motion-comic&language=ES&minMinutes=5" +
            "&maxMinutes=9&narrated=true&label=audience-participation:true";
        var titles = await visitor.GetFromJsonAsync<ListPage<GameCardView>>(filter);
        var card = Assert.Single(titles!.Items);
        Assert.Equal("story", card.Kind);
        Assert.Equal(id, card.Id);
        Assert.Equal(["style:motion-comic", "audience-participation:true"], card.Labels);
        Assert.Equal(Work.Author, card.Story?.Author);
        Assert.Equal(Work.Accessibility, card.Story?.Accessibility);
        Assert.Empty((await visitor.GetFromJsonAsync<ListPage<GameCardView>>("/api/stories?maxMinutes=5"))!.Items);
        Assert.Empty((await visitor.GetFromJsonAsync<ListPage<GameCardView>>("/api/stories?narrated=false"))!.Items);
        Assert.Empty((await visitor.GetFromJsonAsync<ListPage<GameCardView>>("/api/stories?label=audience-participation:false"))!.Items);
        await TeamPeople.AssertProblemAsync(await visitor.GetAsync("/api/stories?label=genre:puzzle"),
            HttpStatusCode.BadRequest, "invalid-request");
        await TeamPeople.AssertProblemAsync(await visitor.GetAsync("/api/stories?language=%25"),
            HttpStatusCode.BadRequest, "invalid-request");
        people.Accounts.Publish(workspace, limits: new() { ["games"] = 2 });
        await TeamPeople.AssertProblemAsync(await editor.PostAsJsonAsync(path, body with { slug = "another" }),
            HttpStatusCode.PaymentRequired, "quota-exceeded");
    }

    [PostgresTheory]
    [InlineData("games")]
    [InlineData("stories")]
    public async Task A_title_with_mature_themes_opens_after_its_current_notice_only(string catalog)
    {
        await using var people = await TeamPeople.CreateAsync();
        using var editor = people.As("editor");
        using var reader = people.As("reader");
        using var anonymous = people.Anonymous();
        var workspace = people.Accounts.Team("advisory-tests", "editor");
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var story = catalog == "stories" ? Work : null;
        const string notes = "Family bereavement";
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, story: story,
            rating: new(ContentRating.Mature, notes));
        var (list, path) = ($"/api/{catalog}", $"/api/{catalog}/{id}");
        var acknowledge = $"/api/games/{id}/acknowledge";
        Assert.Empty((await anonymous.GetFromJsonAsync<ListPage<GameCardView>>(list))!.Items);
        var advisory = Assert.Single((await anonymous.GetFromJsonAsync<ListPage<GameCardView>>(list + "?includeMature=true"))!.Items);
        Assert.True(advisory.RequiresAcknowledgement);
        Assert.Equal("", advisory.Description);
        Assert.Equal(story is null ? null : "", advisory.Story?.Author);
        Assert.Equal((ContentRating.Mature, notes), (advisory.Suitability, advisory.ContentNotes));
        Assert.True((await reader.GetFromJsonAsync<GameCardView>(path))!.RequiresAcknowledgement);
        var blocked = await reader.PostAsJsonAsync(path + "/launch", new { });
        Assert.True(blocked.StatusCode == HttpStatusCode.NotFound, await blocked.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound,
            (await reader.PostAsJsonAsync(acknowledge, new { contentNotes = "Incorrect" })).StatusCode);
        var confirmed = await reader.PostAsJsonAsync(acknowledge, new { contentNotes = notes });
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        var cookie = Assert.Single(confirmed.Headers.GetValues("Set-Cookie")).Split(';')[0];
        reader.DefaultRequestHeaders.Add("Cookie", cookie);
        anonymous.DefaultRequestHeaders.Add("Cookie", cookie);
        Assert.True((await anonymous.GetFromJsonAsync<GameCardView>(path))!.RequiresAcknowledgement);
        var detail = await reader.GetFromJsonAsync<GameCardView>(path);
        Assert.False(detail!.RequiresAcknowledgement);
        Assert.Equal(story?.Author, detail.Story?.Author);
        Assert.Equal((ContentRating.Mature, notes), (detail.Suitability, detail.ContentNotes));
        Assert.Equal(HttpStatusCode.OK, (await reader.PostAsJsonAsync(path + "/launch", new { })).StatusCode);
        var record = await db.Games.SingleAsync(g => g.Id == id);
        record.LiveContentNotes = "A different notice";
        await db.SaveChangesAsync();
        Assert.True((await reader.GetFromJsonAsync<GameCardView>(path))!.RequiresAcknowledgement);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.PostAsJsonAsync(path + "/launch", new { })).StatusCode);
        record.HiddenAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(path)).StatusCode);
        Assert.Empty((await reader.GetFromJsonAsync<ListPage<GameCardView>>(list + "?includeMature=true"))!.Items);
        Assert.False(await db.GameSaves.AnyAsync());
    }

    [PostgresFact]
    public async Task Continue_rechecks_access_and_rollout_switches_gate_direct_reads_writes_and_discovery()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var editor = people.As("editor");
        var workspace = people.Accounts.Team("limited-edition", "editor");
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var id = await Seed(db, workspace, Work);
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        db.GameSaves.Add(new GameSaveRecord
        {
            GameId = id, Subject = "editor", Slot = "autosave", Revision = Guid.NewGuid(),
            UpdatedAt = DateTimeOffset.UtcNow, DataJson = "{\"privatePath\":true}"
        });
        await db.SaveChangesAsync();
        var personal = await editor.GetFromJsonAsync<JsonElement[]>("/api/me/saves");
        Assert.Equal("story", Assert.Single(personal!).GetProperty("kind").GetString());
        var rows = await editor.GetFromJsonAsync<JsonElement[]>("/api/continue");
        var card = Assert.Single(rows!);
        Assert.Equal(id, card.GetProperty("id").GetGuid());
        Assert.DoesNotContain("privatePath", card.GetRawText());
        await using var disabled = new AyrportApiFactory(new()
        {
            ["ConnectionStrings:Database"] = people.ConnectionString,
            ["Stories:Uploads"] = "false", ["Stories:Reading"] = "false"
        }, configure: builder => builder.UseTestSubject("editor", [])) { Accounts = people.Accounts };
        using var gated = disabled.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await gated.GetAsync("/api/stories")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await gated.GetAsync($"/api/stories/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await gated.GetAsync($"/api/stories/{id}?preview=true")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await gated.GetAsync($"/api/games/{game}")).StatusCode);
        Assert.Empty((await gated.GetFromJsonAsync<GameCardView[]>("/api/continue"))!);
        var create = await gated.PostAsJsonAsync($"/api/workspaces/{workspace}/games",
            new { slug = "locked", title = "Locked", kind = "story", story = Work });
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        await db.Games.Where(g => g.Id == id).ExecuteUpdateAsync(q => q.SetProperty(g => g.IsPublished, false));
        Assert.Empty((await editor.GetFromJsonAsync<GameCardView[]>("/api/continue"))!);
        Assert.True(await db.GameSaves.AnyAsync());
    }

    private static async Task<Guid> Seed(AyrportDbContext db, string workspace, StoryMetadata story)
    {
        var id = Guid.NewGuid();
        var release = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        db.Games.Add(new GameRecord
        {
            Id = id, WorkspaceId = workspace, Title = "The bell", Slug = "bell", Description = "Hear it ring",
            Audience = GameAudience.Public, ActiveReleaseId = release, IsPublished = true, Kind = "story",
            Story = story, CreatedAt = now, UpdatedAt = now
        });
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = release, GameId = id, Sha256 = new string('e', 64), StorageKey = "r", IsValidated = true,
            CreatedAt = now, ValidatedAt = now
        });
        await db.SaveChangesAsync();
        return id;
    }
}
