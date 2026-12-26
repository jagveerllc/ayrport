using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Common;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

/// <summary>
/// Likes and "More like this" through the API against PostgreSQL: one like per signed-in player and game, with the
/// game page's access; counts on the page and the catalog's Top rated order; similar games by genre; and the player's
/// likes going with their data.
/// </summary>
public sealed class GameLikesPostgresTests
{
    [PostgresFact]
    public async Task Players_like_games_they_may_play_once_each_and_their_likes_go_with_their_data()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1", "pub@example.com");
        var player = people.As("player-1", "player@example.com");
        var stranger = people.As("stranger-1", "stranger@example.com");
        var anonymous = people.Anonymous();
        var workspace = await PlayableGames.PersonalAsync(publisher);
        Guid liked, alike, other, secret;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            other = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Other");
            alike = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Alike");
            liked = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Liked");
            secret = await PlayableGames.SeedAsync(db, workspace, GameAudience.Private, title: "Secret");
            foreach (var (game, labels) in new[]
                     {
                         (liked, new[] { "genre:puzzle" }), (alike, new[] { "genre:puzzle", "style:3d" }), (other, new[] { "genre:racing" }),
                         (secret, new[] { "genre:puzzle" })
                     })
                await db.Games.Where(g => g.Id == game).ExecuteUpdateAsync(set => set
                    .SetProperty(g => g.Labels, labels).SetProperty(g => g.LiveLabels, labels));
        }

        async Task<JsonElement> LikeAsync(HttpClient client, Guid game, bool like)
        {
            var response = like
                ? await client.PutAsync($"/api/games/{game}/like", null)
                : await client.DeleteAsync($"/api/games/{game}/like");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        static (bool, int) Like(JsonElement answer) =>
            (answer.GetProperty("liked").GetBoolean(), answer.GetProperty("likes").GetInt32());

        Assert.Equal((true, 1), Like(await LikeAsync(player, liked, true)));
        Assert.Equal((true, 1), Like(await LikeAsync(player, liked, true)));
        Assert.Equal((true, 2), Like(await LikeAsync(stranger, liked, true)));
        Assert.Equal((false, 1), Like(await LikeAsync(player, liked, false)));
        Assert.Equal((false, 1), Like(await LikeAsync(player, liked, false)));
        Assert.Equal((true, 2), Like(await LikeAsync(player, liked, true)));
        Assert.Equal((true, 1), Like(await LikeAsync(player, alike, true)));
        // Signed out: sign in. A game the player may not see: nothing to learn about it.
        await TeamPeople.AssertProblemAsync(await anonymous.PutAsync($"/api/games/{liked}/like", null),
            HttpStatusCode.Unauthorized, "sign-in-required");
        await TeamPeople.AssertProblemAsync(await player.PutAsync($"/api/games/{secret}/like", null),
            HttpStatusCode.NotFound, "not-found");
        await TeamPeople.AssertProblemAsync(await player.PutAsync($"/api/games/{Guid.NewGuid()}/like", null),
            HttpStatusCode.NotFound, "not-found");

        // The page counts them and tells a signed-in player whether they like it.
        var page = await player.GetFromJsonAsync<JsonElement>($"/api/games/{liked}");
        Assert.Equal((2, true, 0L), (page.GetProperty("likes").GetInt32(), page.GetProperty("liked").GetBoolean(),
            page.GetProperty("plays").GetInt64()));
        var mine = await stranger.GetFromJsonAsync<JsonElement>($"/api/games/{other}");
        Assert.False(mine.GetProperty("liked").GetBoolean());
        var signedOut = await anonymous.GetFromJsonAsync<JsonElement>($"/api/games/{liked}");
        Assert.Equal(JsonValueKind.Null, signedOut.GetProperty("liked").ValueKind);

        // Top rated, then newest first; every card has its counts.
        var top = (await anonymous.GetFromJsonAsync<ListPage<JsonElement>>("/api/games?sort=top"))!.Items;
        Assert.Equal([liked.ToString(), alike.ToString(), other.ToString()],
            top.Select(g => g.GetProperty("id").GetString()!).ToArray());
        Assert.Equal([2, 1, 0], top.Select(g => g.GetProperty("likes").GetInt32()).ToArray());
        Assert.False(top[0].TryGetProperty("liked", out var cardLiked) && cardLiked.ValueKind != JsonValueKind.Null);
        await TeamPeople.AssertProblemAsync(await anonymous.GetAsync("/api/games?sort=best"),
            HttpStatusCode.BadRequest, "invalid-request");
        await TeamPeople.AssertProblemAsync(await anonymous.GetAsync("/api/games?mobile=yes"),
            HttpStatusCode.BadRequest, "invalid-request");
        Assert.Empty((await anonymous.GetFromJsonAsync<ListPage<JsonElement>>("/api/games?mobile=true"))!.Items);

        // More like this: other catalog games sharing a label, with the game's own access.
        var similar = (await anonymous.GetFromJsonAsync<JsonElement[]>($"/api/games/{liked}/similar"))!;
        Assert.Equal([alike.ToString()], similar.Select(g => g.GetProperty("id").GetString()!).ToArray());
        Assert.Equal(1, similar[0].GetProperty("likes").GetInt32());
        Assert.Empty((await anonymous.GetFromJsonAsync<JsonElement[]>($"/api/games/{other}/similar"))!);
        await TeamPeople.AssertProblemAsync(await stranger.GetAsync($"/api/games/{secret}/similar"),
            HttpStatusCode.NotFound, "not-found");

        // Deleting the player's data takes their likes, and their part of each count.
        var deleted = await player.PostAsJsonAsync("/api/me/data/delete", new { confirm = "player@example.com" });
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(2, (await deleted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted")
            .GetProperty("likes").GetInt32());
        await using (var db = people.Db())
            Assert.Equal(["stranger-1"], await db.GameLikes.Select(l => l.Subject).ToListAsync());
        Assert.Equal(1, (await anonymous.GetFromJsonAsync<JsonElement>($"/api/games/{liked}"))
            .GetProperty("likes").GetInt32());
    }
}
