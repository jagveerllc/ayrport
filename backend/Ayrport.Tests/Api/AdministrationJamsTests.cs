using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Application.Jams;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

public sealed partial class AdministrationEndpointsTests
{
    [PostgresFact]
    public async Task Jam_management_is_delegated_and_upcoming_themes_stay_private()
    {
        await using var people = await StartAsync(jams: true);
        using var client = people.Anonymous();
        using var legacy = people.As("legacy");
        using var maker = people.As("editor");
        await using var db = people.Db();
        var manifest = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Api/Fixtures/administration-jams-manifest.json"));
        var pin = Convert.ToHexStringLower(SHA256.HashData(manifest));
        var response = await client.SendAsync(Request(Root + "/manifest", "manifest"));
        Assert.Equal(manifest, await response.Content.ReadAsByteArrayAsync());
        const string prefix = Root + "/resources/";
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Request(prefix + "jams", "jams.read"))).StatusCode);
        async Task<IReadOnlyList<JamItem>> Page(string resource = "jams")
        {
            var result = await client.SendAsync(Request(prefix + resource, resource + ".read", manifestDigest: pin));
            result.EnsureSuccessStatusCode();
            return (await result.Content.ReadFromJsonAsync<ListPage<JamItem>>())!.Items;
        }

        Task<HttpResponseMessage> Change(JamItem row, string action, Dictionary<string, string>? values = null, Guid? id = null,
            string? reason = null)
        {
            var requestId = id ?? Guid.NewGuid();
            var resource = action == "remove" ? "jam-entries" : "jams";
            var command = new { itemId = row.Id, revision = row.Revision, requestId, values,
                reason = reason ?? (action is "delete" or "remove" ? "Calendar checked" : "") };
            return client.SendAsync(Request(prefix + resource + "/actions/" + action, resource + "." + action,
                payload: JsonSerializer.SerializeToUtf8Bytes(command), requestId: requestId, manifestDigest: pin));
        }

        var now = DateTime.UtcNow;
        Dictionary<string, string> Dates(int start, int end, int voting) => new()
        {
            ["title"] = "First snow", ["theme"] = "Little lantern", ["description"] = "",
            ["startsAt"] = now.AddDays(start).ToString("O"), ["endsAt"] = now.AddDays(end).ToString("O"),
            ["votingEndsAt"] = now.AddDays(voting).ToString("O")
        };

        Assert.Empty(await Page());
        var create = new JamItem("new", "new", [], []);
        Assert.Equal(HttpStatusCode.BadRequest, (await Change(create, "create", Dates(1, 3, 2))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Change(create, "create")).StatusCode);
        var requested = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await Change(create, "create", Dates(1, 2, 3), requested)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Change(create, "create", Dates(1, 2, 3), requested)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Change(create, "create", Dates(2, 3, 4), requested)).StatusCode);
        var upcoming = Assert.Single(await Page());
        Assert.Equal(["edit", "delete"], upcoming.Actions);
        Assert.Equal("Little lantern", upcoming.Values["theme"]);
        var path = $"/api/jams/{upcoming.Id}";
        foreach (var viewer in new[] { client, legacy })
        {
            var list = (await viewer.GetFromJsonAsync<JamListView>("/api/jams"))!;
            Assert.False(list.CanManage);
            Assert.Null(Assert.Single(list.Items).Theme);
            Assert.Null((await viewer.GetFromJsonAsync<JamPageView>(path))!.Jam.Theme);
        }
        Assert.DoesNotContain("Little lantern", await client.GetStringAsync("/api/pages/jams/" + upcoming.Id));
        Assert.False((await legacy.PostAsJsonAsync("/api/jams", Dates(1, 2, 3))).IsSuccessStatusCode);
        Assert.False((await legacy.PutAsJsonAsync(path, Dates(1, 2, 3))).IsSuccessStatusCode);
        Assert.False((await legacy.DeleteAsync(path)).IsSuccessStatusCode);

        Assert.Equal(HttpStatusCode.OK, (await Change(upcoming, "edit", Dates(-1, 2, 3))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Change(upcoming, "delete")).StatusCode);
        Assert.Equal("Little lantern", (await client.GetFromJsonAsync<JamPageView>(path))!.Jam.Theme);
        var workspace = people.Accounts.Team("works", "editor");
        people.Accounts.Publish(workspace);
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var entry = path + "/entries/" + game;
        Assert.Equal(HttpStatusCode.NoContent, (await maker.PutAsync(entry, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await legacy.DeleteAsync(entry)).StatusCode);
        var previous = Assert.Single(await Page("jam-entries"));
        Assert.Equal(HttpStatusCode.NoContent, (await maker.DeleteAsync(entry)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await maker.PutAsync(entry, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Change(previous, "remove")).StatusCode);
        var current = Assert.Single(await Page("jam-entries"));
        Assert.Equal(game.ToString("D"), current.Values["game"]);
        Assert.Equal(HttpStatusCode.OK, (await Change(current, "remove")).StatusCode);
        Assert.Empty(await Page("jam-entries"));
        var open = Assert.Single(await Page());
        Assert.Equal(HttpStatusCode.BadRequest, (await Change(open, "delete", reason: " ")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Change(open, "delete")).StatusCode);
        Assert.False(await db.Jams.AnyAsync());
        Assert.True(await db.Games.AnyAsync(g => g.Id == game));
    }
}
