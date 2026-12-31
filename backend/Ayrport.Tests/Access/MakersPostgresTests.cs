using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Access;

/// <summary>Who sees a title, its page and its maker, when people block each other or a moderator hides someone.</summary>
public sealed class MakersPostgresTests
{
    private const string Player = "player";

    [PostgresFact]
    public async Task A_block_hides_titles_both_ways_and_a_hidden_maker_is_gone_for_everyone_but_the_team()
    {
        await using var people = await TeamPeople.CreateAsync();
        var team = people.Accounts.Team("night-owls", "owner");
        people.Accounts.Publish(team);
        await using var db = people.Db();
        await db.KnowAsync(team, handle: "night-owls");
        var game = await PlayableGames.SeedAsync(db, team, GameAudience.Public, title: "Space Race");
        using var guest = people.Anonymous();
        using var player = people.As(Player);
        using var owner = people.As("owner");
        (await player.GetAsync("/api/me/player-name")).EnsureSuccessStatusCode();
        var me = people.Accounts.Personal(Player);

        await AssertSeesAsync(guest, game, true);
        await AssertSeesAsync(player, game, true);
        foreach (var (source, target) in new[] { (me, team), (team, me) })
        {
            await db.RelateAsync(source, RelationKinds.Block, target);
            await AssertSeesAsync(player, game, false);
            await AssertSeesAsync(guest, game, true);
            await db.Set<ProfileRelation>().ExecuteDeleteAsync();
        }

        await db.HideAsync(team);
        await AssertSeesAsync(guest, game, false);
        await AssertSeesAsync(player, game, false);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/workspaces/{team}/games/{game}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/games/{game}?preview=true")).StatusCode);

        await db.HideAsync(team, hidden: false);
        await AssertSeesAsync(guest, game, true);
        // A maker that this instance doesn't know may be hidden or blocked: nobody sees the title until Accounts answers.
        await db.Set<Profile>().Where(p => p.Id == team).ExecuteDeleteAsync();
        await AssertSeesAsync(guest, game, false);
    }

    private static async Task AssertSeesAsync(HttpClient client, Guid game, bool seen)
    {
        foreach (var list in new[] { "/api/games", "/api/works?kind=game" })
            Assert.Equal(seen, (await client.GetStringAsync(list)).Contains(game.ToString(), StringComparison.Ordinal));
        Assert.Equal(seen ? HttpStatusCode.OK : HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/games/{game}")).StatusCode);
        Assert.Equal(seen ? HttpStatusCode.OK : HttpStatusCode.NotFound,
            (await client.GetAsync("/api/profiles/night-owls")).StatusCode);
    }

    [PostgresFact]
    public async Task Publishing_for_everyone_needs_a_handle_and_a_maker_that_nobody_hid()
    {
        await using var people = await WithoutHandlesAsync();
        using var ada = people.As("ada");
        var mine = people.Accounts.Personal("ada");
        people.Accounts.Publish(mine);
        await using var db = people.Db();
        var game = await PlayableGames.SeedAsync(db, mine, GameAudience.Public, published: false);
        await db.Set<Profile>().Where(p => p.Id == mine).ExecuteUpdateAsync(p => p.SetProperty(x => x.Handle, (string?)null));
        var path = $"/api/workspaces/{mine}/games/{game}";
        async Task<HttpResponseMessage> Publish() =>
            await ada.PutAsJsonAsync(path + "/publication", PublicationBody.For(await db.Games.AsNoTracking().SingleAsync(g => g.Id == game)));

        await TeamPeople.AssertProblemAsync(await Publish(), HttpStatusCode.Conflict, "handle-needed");
        await db.Set<Profile>().Where(p => p.Id == mine).ExecuteUpdateAsync(p => p.SetProperty(x => x.Handle, "ada"));
        await db.HideAsync(mine);
        await TeamPeople.AssertProblemAsync(await Publish(), HttpStatusCode.Forbidden, "profile-hidden");
        await db.HideAsync(mine, hidden: false);
        Assert.Equal(HttpStatusCode.OK, (await Publish()).StatusCode);
        Assert.Equal("ada", (await JsonAsync(ada, $"/api/games/{game}")).GetProperty("maker").GetProperty("handle").GetString());

        // For named people and a Team no page is needed, so neither is a handle.
        await db.Games.Where(g => g.Id == game).ExecuteUpdateAsync(g => g
            .SetProperty(x => x.IsPublished, false).SetProperty(x => x.Audience, GameAudience.People));
        await db.Set<Profile>().Where(p => p.Id == mine).ExecuteUpdateAsync(p => p.SetProperty(x => x.Handle, (string?)null));
        Assert.Equal(HttpStatusCode.OK, (await Publish()).StatusCode);
    }

    [PostgresFact]
    public async Task A_page_lists_the_makers_titles_and_an_unlisted_title_gives_nobody_a_page()
    {
        await using var people = await TeamPeople.CreateAsync();
        var (team, other) = (people.Accounts.Team("night-owls", "owner"), people.Accounts.Team("larks", "owner"));
        people.Accounts.Publish(team);
        people.Accounts.Publish(other);
        await using var db = people.Db();
        await db.KnowAsync(team, handle: "night-owls", name: "Night Owls");
        await db.KnowAsync(other, handle: "larks");
        var secret = await PlayableGames.SeedAsync(db, team, GameAudience.Unlisted, title: "Playtest");
        var elsewhere = await PlayableGames.SeedAsync(db, other, GameAudience.Public, title: "Dawn");
        using var guest = people.Anonymous();
        using var player = people.As(Player);
        (await player.GetAsync("/api/me/player-name")).EnsureSuccessStatusCode();

        // Whoever has the address reads who made it, without a link to a page that isn't there.
        var maker = (await JsonAsync(guest, $"/api/games/{secret}")).GetProperty("maker");
        Assert.Equal(("Night Owls", JsonValueKind.Null), (maker.GetProperty("name").GetString(), maker.GetProperty("handle").ValueKind));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/api/profiles/night-owls")).StatusCode);

        var game = await PlayableGames.SeedAsync(db, team, GameAudience.Public, title: "Space Race");
        var page = await JsonAsync(guest, "/api/profiles/night-owls");
        Assert.Contains("Night Owls", page.GetRawText());
        Assert.Equal([game], await TitlesAsync(guest, $"/api/works?maker={team}"));
        Assert.Equal([elsewhere], await TitlesAsync(guest, $"/api/works?maker={other}"));

        // Only the titles of those one follows, and nobody's without following anyone.
        string[] lists = ["/api/works?following=true", "/api/games?following=true"];
        foreach (var list in lists)
            Assert.Empty(await TitlesAsync(player, list));
        await db.RelateAsync(people.Accounts.Personal(Player), RelationKinds.Follow, team);
        foreach (var list in lists)
        {
            Assert.Equal([game], await TitlesAsync(player, list));
            Assert.Empty(await TitlesAsync(guest, list));
        }
    }

    [PostgresFact]
    public async Task Comments_follow_blocks_but_a_titles_editors_still_moderate_all_of_them()
    {
        await using var people = await WithoutHandlesAsync();
        var team = people.Accounts.Team("works", "owner", ("member", WorkspaceRole.Member));
        people.Accounts.Publish(team);
        await using var db = people.Db();
        var game = await PlayableGames.SeedAsync(db, team, GameAudience.Public);
        using var player = people.As(Player);
        using var reader = people.As("reader");
        using var member = people.As("member");
        using var guest = people.Anonymous();
        var comments = $"/api/games/{game}/comments";
        foreach (var client in new[] { reader, member }) (await client.GetAsync("/api/me/player-name")).EnsureSuccessStatusCode();
        Task<HttpResponseMessage> Say(string text) => player.PostAsJsonAsync(comments, new { text, clientRequestId = Guid.NewGuid() });
        (await Say("The jump is late")).EnsureSuccessStatusCode();
        var author = people.Accounts.Personal(Player);

        async Task<bool> Sees(HttpClient client) => (await client.GetStringAsync(comments)).Contains("The jump is late", StringComparison.Ordinal);
        foreach (var subject in new[] { "reader", "member" })
            await db.RelateAsync(people.Accounts.Personal(subject), RelationKinds.Block, author);
        Assert.Equal((false, true, true), (await Sees(reader), await Sees(member), await Sees(guest)));
        await db.HideAsync(author);
        Assert.False(await Sees(guest));
        await TeamPeople.AssertProblemAsync(await Say("Me again"),
            HttpStatusCode.Forbidden, "profile-hidden");
        await db.Set<Profile>().Where(p => p.Id == author)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.Hidden, false).SetProperty(x => x.Handle, (string?)null));
        await TeamPeople.AssertProblemAsync(await Say("Who am I?"),
            HttpStatusCode.Conflict, "handle-needed");
    }

    /// <summary>Hosts whose Accounts, asked about somebody without a handle, says that they still have none.</summary>
    private static Task<TeamPeople> WithoutHandlesAsync() => TeamPeople.CreateAsync((connection, subject, claims) =>
        new AyrportApiFactory(new() { ["ConnectionStrings:Database"] = connection },
            configure: web => web.UseTestSubject(subject, claims).ConfigureTestServices(services =>
                services.AddSingleton(new StubAccounts(Unnamed).Transport))));

    private static HttpResponseMessage Unnamed(HttpRequestMessage request)
    {
        Assert.Equal("/v1/profiles", request.RequestUri!.AbsolutePath);
        using var asked = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
        return StubAccounts.Json(JsonSerializer.Serialize(new
        {
            profiles = asked.RootElement.GetProperty("ids").EnumerateArray().Select(id => new
            {
                id = id.GetString(), kind = "person", handle = (string?)null, oldHandles = Array.Empty<string>(),
                links = Array.Empty<string>(), hidden = false
            })
        }));
    }

    private static async Task<JsonElement> JsonAsync(HttpClient client, string path) =>
        await client.GetFromJsonAsync<JsonElement>(path);

    private static async Task<IEnumerable<Guid>> TitlesAsync(HttpClient client, string path) =>
        (await JsonAsync(client, path)).GetProperty("items").EnumerateArray().Select(w => w.GetProperty("id").GetGuid());
}
