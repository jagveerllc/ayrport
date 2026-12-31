using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using static Ayrport.Tests.TestSupport.ConnectorApi;

namespace Ayrport.Tests.Api;

/// <summary>What an assistant does to a title that is there: its pictures, scores and details, and reading a version to go on from.</summary>
public sealed class ConnectorStudioTests : ConnectorWorkshop
{
    private static object Page(string content = "<!doctype html><title>Tide</title>") => new { path = "index.html", content };

    private async Task<(Guid Id, JsonElement Ready)> GameAsync(string title = "Tide")
    {
        var ready = await ReadyAsync(await Call("ayrport_save_artifact", new { title, files = new[] { Page() } }));
        return (ready.GetProperty("titleId").GetGuid(), ready);
    }

    private async Task<string> TokenAsync(Guid titleId) =>
        (await Call("ayrport_title", new { titleId })).GetProperty("title").GetProperty("stateToken").GetString()!;

    private async Task<JsonElement[]> PicturesAsync(Guid titleId) =>
        [.. (await Call("ayrport_title", new { titleId })).GetProperty("artwork").GetProperty("pictures").EnumerateArray()];

    private static string[] Texts(IEnumerable<JsonElement> pictures) => [.. pictures.Select(picture => picture.GetProperty("altText").GetString()!)];

    private static string Next(JsonElement answer) => answer.GetProperty("next").GetString()!;

    [PostgresFact]
    public async Task A_game_gets_its_logo_cover_and_screenshots()
    {
        api.Chat = request => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri!.AbsolutePath == "/logo" ? TestImages.Png(256, 256) : TestImages.Jpeg(1280, 720))
        };
        var (titleId, ready) = await GameAsync();
        Assert.Contains("ayrport_save_artwork", Next(ready));

        var saved = await Call("ayrport_save_artwork", new
        {
            titleId, logo = ChatFile("logo"), logoAltText = "A wave", files = new[] { ChatFile("play") },
            pictures = new object[]
            {
                new { altText = "A lighthouse", svg = Drawing }, new { altText = "Level 1", kind = "screenshot", caption = "The first tide" },
                new { altText = "Level 2", kind = "screenshot" }
            }
        });
        Assert.Equal(("Waiting", true), (saved.GetProperty("status").GetString(), saved.GetProperty("artwork").GetBoolean()));
        var missing = Assert.Single(saved.GetProperty("missingFiles").EnumerateArray());
        Assert.Equal((3, "picture", "screenshot", "Level 2"), (missing.GetProperty("index").GetInt32(), missing.GetProperty("kind").GetString(),
            missing.GetProperty("role").GetString(), missing.GetProperty("description").GetString()));
        using (var shown = await SendAsync(Link(saved)))
        {
            var work = await shown.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(work.GetProperty("artwork").GetBoolean());
            Assert.Equal(["logo", "illustration", "screenshot", "screenshot"], work.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("role").GetString()));
        }
        // A new version meanwhile leaves the link alone.
        await Call("ayrport_save_artifact", new { titleId, zip = ChatFile("gone.zip") });
        Assert.Equal("Uploaded", (await SentAsync(Link(saved), 3, TestImages.Png(640, 360))).GetProperty("state").GetString());

        Assert.Contains("private draft", Next(await ReadyAsync(saved)));

        var pictures = await PicturesAsync(titleId);
        Assert.Equal(["A wave", "A lighthouse", "Level 1", "Level 2"], Texts(pictures));
        Assert.All(pictures, picture => Assert.Equal("Ready", picture.GetProperty("status").GetString()));
        // They belong to the listing: no version has them, and they stay when the work that brought them is gone.
        Assert.Equal(1, await CountAsync(db => db.GameReleases));
        await DbAsync(async db =>
        {
            await db.PendingWorks.ExecuteDeleteAsync();
            Assert.Equal(0, await new GameMediaRepository(db).DiscardAbandonedAsync(DateTimeOffset.UtcNow, default));
        });
        await PublishAsync(ready);
        var page = await visitor.GetFromJsonAsync<JsonElement>($"/api/games/{titleId}");
        Assert.Equal("A wave", page.GetProperty("media").GetProperty("logo").GetProperty("altText").GetString());
        var cover = page.GetProperty("media").GetProperty("gallery")[0].GetProperty("renditions");
        Assert.Equal(("image/svg+xml", "image/webp"), (cover.GetProperty("full").GetProperty("mediaType").GetString(), cover.GetProperty("preview").GetProperty("mediaType").GetString()));
    }

    [PostgresFact]
    public async Task Pictures_can_be_described_again_put_in_order_and_removed()
    {
        var (titleId, ready) = await GameAsync();
        await ReadyAsync(await Call("ayrport_save_artwork", new
        {
            titleId, pictures = new[] { "One", "Two", "Three" }.Select(altText => new { altText, caption = "Old", svg = Drawing.Replace("0 0 1200 800", "0 0 600 400") })
        }));
        var ids = (await PicturesAsync(titleId)).Select(picture => picture.GetProperty("id").GetGuid()).ToArray();
        var stateToken = await TokenAsync(titleId);
        Assert.Contains("no picture", await RefusalAsync(mcp, "ayrport_edit_artwork", new { titleId, stateToken, remove = new[] { ids[0], Guid.NewGuid() } }));
        Assert.Contains("no picture", await RefusalAsync(mcp, "ayrport_edit_artwork", new { titleId, stateToken, remove = new[] { Guid.Empty } }));
        Assert.Contains("none that you remove", await RefusalAsync(mcp, "ayrport_edit_artwork", new { titleId, stateToken, remove = new[] { ids[0] }, order = new[] { ids[0] } }));
        foreach (var (pictures, remove) in new (object[], Guid[])[]
                 {
                     ([new { id = ids[1], altText = "Second" }, new { id = ids[1], caption = "" }], []), ([new { id = ids[0], altText = "First" }], [ids[0]])
                 })
            Assert.Contains("one change for picture", await RefusalAsync(mcp, "ayrport_edit_artwork", new { titleId, stateToken, pictures, remove }));
        await RefusalAsync(mcp, "ayrport_edit_artwork", new { titleId, stateToken });
        Assert.Equal(["One", "Two", "Three"], Texts(await PicturesAsync(titleId)));

        var edited = await Call("ayrport_edit_artwork", new
        {
            titleId, stateToken, pictures = new object[] { new { id = ids[1], altText = "Second", kind = "screenshot" }, new { id = ids[2], caption = "" } },
            order = new[] { ids[2] }, remove = new[] { ids[0] }
        });

        var left = edited.GetProperty("artwork").GetProperty("pictures").EnumerateArray().ToArray();
        Assert.Equal(["Three", "Second"], Texts(left));
        Assert.Equal((JsonValueKind.Null, "Old", "screenshot"), (left[0].GetProperty("caption").ValueKind, left[1].GetProperty("caption").GetString(), left[1].GetProperty("kind").GetString()));
        Assert.Equal(6, edited.GetProperty("artwork").GetProperty("roomLeft").GetInt32());
        Assert.Contains("changed meanwhile", await RefusalAsync(mcp, "ayrport_edit_artwork", new { titleId, stateToken, order = new[] { ids[1] } }));

        // What everyone sees needs the permission to publish, also over a link from before.
        var waiting = await Call("ayrport_save_artwork", new { titleId, logoAltText = "A wave" });
        api.Scopes = "ayrport.read ayrport.write";
        var writing = await Call("ayrport_save_artwork", new { titleId, logoAltText = "Another wave" });
        api.Scopes = "ayrport.read ayrport.write ayrport.publish";
        using (var replaced = await SendAsync(Link(waiting), 0, TestImages.Png(256, 256))) Assert.Equal(HttpStatusCode.NotFound, replaced.StatusCode);
        await PublishAsync(ready);
        // Other sites show no SVG, so the picture they get is never the drawing itself, also when its size fits best.
        Assert.Contains($"/media/{ids[2]}/thumb", await visitor.GetStringAsync("/api/works"));
        using (var refused = await SendAsync(Link(writing), 0, TestImages.Png(256, 256)))
            await TeamPeople.AssertProblemAsync(refused, HttpStatusCode.Forbidden, "insufficient-scope");
        api.Scopes = "ayrport.read ayrport.write";
        stateToken = await TokenAsync(titleId);
        Assert.Contains("publishing permission", await RefusalAsync(mcp, "ayrport_edit_artwork", new { titleId, stateToken, remove = new[] { ids[1] } }));
        Assert.Contains("publishing permission", await RefusalAsync(mcp, "ayrport_save_artwork", new { titleId, pictures = new[] { new { altText = "Four", svg = Drawing } } }));
        api.Workspace = "ws_other";
        api.Scopes = "ayrport.read ayrport.write ayrport.publish";
        await RefusalAsync(mcp, "ayrport_edit_artwork", new { titleId, stateToken, remove = new[] { ids[1] } });
        await RefusalAsync(mcp, "ayrport_save_artwork", new { titleId, pictures = new[] { new { altText = "Four", svg = Drawing } } });
        await RefusalAsync(mcp, "ayrport_read_version", new { titleId });
    }

    [PostgresFact]
    public async Task Artwork_says_what_is_wrong_before_anything_is_sent()
    {
        var (titleId, _) = await GameAsync();
        object Drawn(int count) => new { titleId, pictures = Enumerable.Range(1, count).Select(n => new { altText = $"Picture {n}", svg = Drawing }) };
        Assert.Contains("room for 8 more", await RefusalAsync(mcp, "ayrport_save_artwork", Drawn(9)));
        await Call("ayrport_save_artwork", Drawn(6));
        Assert.Contains("room for 2 more", await RefusalAsync(mcp, "ayrport_save_artwork", Drawn(3)));
        Assert.Contains("logoAltText", await RefusalAsync(mcp, "ayrport_save_artwork", new { titleId, logo = ChatFile("logo") }));
        Assert.Contains("Describe each file", await RefusalAsync(mcp, "ayrport_save_artwork", new { titleId, files = new[] { ChatFile("a") }, logoAltText = "A wave" }));
        Assert.Contains("illustration or a screenshot", await RefusalAsync(mcp, "ayrport_save_artwork", new { titleId, pictures = new[] { new { altText = "A", kind = "logo", svg = Drawing } } }));
        Assert.Contains("Picture 1: ", await RefusalAsync(mcp, "ayrport_save_artwork", new { titleId, pictures = new[] { new { altText = "A", svg = "<svg/>" } } }));
        await RefusalAsync(mcp, "ayrport_save_artwork", new { titleId });
        // A drawing can't be a logo.
        var logo = await Call("ayrport_save_artwork", new { titleId, logoAltText = "A wave" });
        using (var drawing = await SendAsync(Link(logo), 0, System.Text.Encoding.UTF8.GetBytes(Drawing))) Assert.Equal(HttpStatusCode.UnsupportedMediaType, drawing.StatusCode);

    }

    [PostgresFact]
    public async Task A_game_is_read_file_by_file()
    {
        var files = new[] { new { path = "index.html", content = "<!doctype html><script src='js/game.js'></script>" }, new { path = "js/game.js", content = "let score = 1; // 🌊" } };
        var first = await ReadyAsync(await Call("ayrport_save_artifact", new { title = "Tide", files, version = "1" }));
        var titleId = first.GetProperty("titleId").GetGuid();

        var read = (await Call("ayrport_read_version", new { titleId })).GetProperty("package");
        Assert.Equal(3, read.GetProperty("fileCount").GetInt32());
        Assert.Equal(files.Select(file => (file.path, file.content)), read.GetProperty("contents").EnumerateArray()
            .Where(file => file.GetProperty("path").GetString() != "ayrport-game.json")
            .Select(file => (file.GetProperty("path").GetString()!, file.GetProperty("text").GetString()!)).OrderBy(file => file.Item1));

        // A long file comes in parts, and no part ends in the middle of a character.
        var story = string.Concat(Enumerable.Repeat("🌊", 60_000));
        var long1 = "a" + story;
        var second = await ReadyAsync(await Call("ayrport_save_artifact", new { titleId, files = new[] { files[0], new { path = "sea.txt", content = long1 } } }));
        var listed = await Call("ayrport_read_version", new { titleId });
        Assert.Equal(second.GetProperty("releaseId").GetGuid(), listed.GetProperty("releaseId").GetGuid());
        Assert.Equal(("index.html", 3), (Assert.Single(listed.GetProperty("package").GetProperty("contents").EnumerateArray()).GetProperty("path").GetString(),
            listed.GetProperty("package").GetProperty("fileCount").GetInt32()));
        var part = (await Call("ayrport_read_version", new { titleId, paths = new[] { "sea.txt" } })).GetProperty("package").GetProperty("contents")[0];
        var rest = (await Call("ayrport_read_version", new { titleId, paths = new[] { "sea.txt" }, offset = part.GetProperty("nextOffset").GetInt32() })).GetProperty("package").GetProperty("contents")[0];
        Assert.Equal(long1, part.GetProperty("text").GetString() + rest.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, rest.GetProperty("nextOffset").ValueKind);

        Assert.Contains("no file ../index.html", await RefusalAsync(mcp, "ayrport_read_version", new { titleId, paths = new[] { "../index.html" } }));
        Assert.Contains("no file js/game.js", await RefusalAsync(mcp, "ayrport_read_version", new { titleId, paths = new[] { "js/game.js" } }));
        Assert.Contains("let score", (await Call("ayrport_read_version", new { titleId, releaseId = first.GetProperty("releaseId").GetGuid(), paths = new[] { "js/game.js" } })).GetRawText());
        Assert.Contains("no such version", await RefusalAsync(mcp, "ayrport_read_version", new { titleId, releaseId = Guid.NewGuid() }));
        // Another title's version isn't this one's.
        var other = (await GameAsync("Dune")).Id;
        Assert.Contains("no such version", await RefusalAsync(mcp, "ayrport_read_version", new { titleId = other, releaseId = first.GetProperty("releaseId").GetGuid() }));
        // Only a connection that may edit reads what is inside.
        api.Scopes = "ayrport.read";
        Assert.Contains("unavailable", await RefusalAsync(mcp, "ayrport_read_version", new { titleId }));
    }

    [PostgresFact]
    public async Task Scoreboards_and_achievements_are_set_up_one_by_one()
    {
        var (titleId, ready) = await GameAsync();
        var stateToken = await TokenAsync(titleId);
        Assert.Contains("Board best time", await RefusalAsync(mcp, "ayrport_edit_scoring", new
        {
            titleId, stateToken, boards = new[] { new { key = "best time" } }, achievements = new[] { new { id = "first", name = "First tide" } }
        }));
        await RefusalAsync(mcp, "ayrport_edit_scoring", new { titleId, stateToken });
        await RefusalAsync(mcp, "ayrport_edit_scoring", new { titleId, stateToken, removeAchievements = new[] { "none" } });
        Assert.Contains("once", await RefusalAsync(mcp, "ayrport_edit_scoring", new { titleId, stateToken, achievements = new[] { new { id = "a", name = "A" }, new { id = "a", name = "B" } } }));
        Assert.Empty((await Scoring()).GetProperty("achievements").EnumerateArray());

        await Call("ayrport_edit_scoring", new
        {
            titleId, stateToken, boards = new object[] { new { key = "best_time", title = "Best time", order = "ascending", format = "time" }, new { key = "points" } },
            achievements = new object[] { new { id = "first", name = "First tide" }, new { id = "moon", name = "Moon", description = "Play at night", hidden = true } }
        });
        Assert.Contains("changed meanwhile", await RefusalAsync(mcp, "ayrport_edit_scoring", new { titleId, stateToken, removeAchievements = new[] { "moon" } }));
        await Call("ayrport_edit_scoring", new
        {
            titleId, stateToken = await TokenAsync(titleId), achievements = new[] { new { id = "first", name = "The first tide" }, new { id = "shell", name = "Shell" } }, removeAchievements = new[] { "moon" }
        });

        var scoring = await Scoring();
        Assert.Equal([("best_time", "ascending", "time"), ("points", "descending", "integer")], scoring.GetProperty("boards").EnumerateArray()
            .Select(board => (board.GetProperty("key").GetString(), board.GetProperty("order").GetString(), board.GetProperty("format").GetString())));
        Assert.Equal([("first", "The first tide"), ("shell", "Shell")], scoring.GetProperty("achievements").EnumerateArray()
            .Select(one => (one.GetProperty("id").GetString(), one.GetProperty("name").GetString())));

        await PublishAsync(ready);
        api.Scopes = "ayrport.read ayrport.write";
        Assert.Contains("publishing permission", await RefusalAsync(mcp, "ayrport_edit_scoring", new { titleId, stateToken = await TokenAsync(titleId), boards = new[] { new { key = "points", order = "ascending" } } }));
        async Task<JsonElement> Scoring() => (await Call("ayrport_title", new { titleId })).GetProperty("scoring");
    }

    [PostgresFact]
    public async Task Titles_are_found_by_name_and_state()
    {
        await DbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            for (var i = 0; i < 45; i++)
                db.Games.Add(new GameRecord
                {
                    Id = Guid.NewGuid(), WorkspaceId = Team, Slug = $"tide-{i}", Title = $"Tide {i}", Description = "",
                    Kind = "game", CreatedAt = now, UpdatedAt = now.AddMinutes(-i)
                });
            await db.SaveChangesAsync();
        });
        async Task<(int Total, string[] Titles, int? Next)> Find(object args)
        {
            var found = await Call("ayrport_titles", args);
            var items = found.GetProperty("items").EnumerateArray();
            Assert.All(items, item => Assert.Equal("artifact", item.GetProperty("kind").GetString()));
            return (found.GetProperty("total").GetInt32(), [.. items.Select(item => item.GetProperty("title").GetString()!)],
                found.GetProperty("nextOffset") is { ValueKind: JsonValueKind.Number } next ? next.GetInt32() : null);
        }

        var seen = new List<string>();
        for (int? offset = 0; offset is { } from;)
        {
            var (total, titles, next) = await Find(new { offset = from });
            Assert.Equal(45, total);
            seen.AddRange(titles);
            offset = next;
        }
        Assert.Equal(Enumerable.Range(0, 45).Select(i => $"Tide {i}"), seen);
        // Any offset goes on from there, as it always did.
        var odd = await Find(new { offset = 7 });
        Assert.Equal(("Tide 7", 20), (odd.Titles[0], odd.Next));
        Assert.Equal(["Tide 41"], (await Find(new { query = "tide 41", state = "draft" })).Titles);
        Assert.Equal(0, (await Find(new { state = "Published" })).Total);
        Assert.Contains("Draft, Published", await RefusalAsync(mcp, "ayrport_titles", new { state = "lost" }));
        Assert.Contains("offset", await RefusalAsync(mcp, "ayrport_titles", new { offset = -1 }));
        var tool = (await mcp.ListToolsAsync()).Single(t => t.Name == "ayrport_titles");
        Assert.False(tool.JsonSchema.GetProperty("properties").TryGetProperty("kind", out _));
    }
}
