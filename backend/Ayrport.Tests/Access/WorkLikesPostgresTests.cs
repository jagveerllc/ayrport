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
/// Likes and "More like this" through the API against PostgreSQL: one like per signed-in player and work, with the
/// work page's access; counts on the page and the catalog's Top rated order; similar works by genre; and the player's
/// likes going with their data.
/// </summary>
public sealed class WorkLikesPostgresTests
{
    [PostgresFact]
    public async Task Players_like_works_they_may_play_once_each_and_their_likes_go_with_their_data()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1", "pub@example.com");
        var player = people.As("player-1", "player@example.com");
        var stranger = people.As("stranger-1", "stranger@example.com");
        var anonymous = people.Anonymous();
        var workspace = await PlayableWorks.PersonalAsync(publisher);
        Guid liked, alike, other, secret;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            other = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Other");
            alike = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Alike");
            liked = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Liked");
            secret = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Private, title: "Secret");
            foreach (var (work, labels) in new[]
                     {
                         (liked, new[] { "genre:puzzle" }), (alike, new[] { "genre:puzzle", "style:3d" }), (other, new[] { "genre:racing" }),
                         (secret, new[] { "genre:puzzle" })
                     })
                await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(set => set
                    .SetProperty(g => g.Labels, labels).SetProperty(g => g.LiveLabels, labels));
        }

        async Task<JsonElement> LikeAsync(HttpClient client, Guid work, bool like)
        {
            var response = like
                ? await client.PutAsync($"/api/works/{work}/like", null)
                : await client.DeleteAsync($"/api/works/{work}/like");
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
        // Signed out: sign in. A work the player may not see: nothing to learn about it.
        await TeamPeople.AssertProblemAsync(await anonymous.PutAsync($"/api/works/{liked}/like", null),
            HttpStatusCode.Unauthorized, "sign-in-required");
        await TeamPeople.AssertProblemAsync(await player.PutAsync($"/api/works/{secret}/like", null),
            HttpStatusCode.NotFound, "not-found");
        await TeamPeople.AssertProblemAsync(await player.PutAsync($"/api/works/{Guid.NewGuid()}/like", null),
            HttpStatusCode.NotFound, "not-found");

        // The page counts them and tells a signed-in player whether they like it.
        var page = await player.GetFromJsonAsync<JsonElement>($"/api/works/{liked}");
        Assert.Equal((2, true, 0L), (page.GetProperty("likes").GetInt32(), page.GetProperty("liked").GetBoolean(),
            page.GetProperty("plays").GetInt64()));
        var mine = await stranger.GetFromJsonAsync<JsonElement>($"/api/works/{other}");
        Assert.False(mine.GetProperty("liked").GetBoolean());
        var signedOut = await anonymous.GetFromJsonAsync<JsonElement>($"/api/works/{liked}");
        Assert.Equal(JsonValueKind.Null, signedOut.GetProperty("liked").ValueKind);

        // Top rated, then newest first; every card has its counts.
        var top = (await anonymous.GetFromJsonAsync<ListPage<JsonElement>>("/api/works?sort=top"))!.Items;
        Assert.Equal([liked.ToString(), alike.ToString(), other.ToString()],
            top.Select(g => g.GetProperty("id").GetString()!).ToArray());
        Assert.Equal([2, 1, 0], top.Select(g => g.GetProperty("likes").GetInt32()).ToArray());
        Assert.False(top[0].TryGetProperty("liked", out var cardLiked) && cardLiked.ValueKind != JsonValueKind.Null);
        await TeamPeople.AssertProblemAsync(await anonymous.GetAsync("/api/works?sort=best"),
            HttpStatusCode.BadRequest, "invalid-request");
        await TeamPeople.AssertProblemAsync(await anonymous.GetAsync("/api/works?mobile=yes"),
            HttpStatusCode.BadRequest, "invalid-request");
        Assert.Empty((await anonymous.GetFromJsonAsync<ListPage<JsonElement>>("/api/works?mobile=true"))!.Items);

        // More like this: other catalog works sharing a label, with the work's own access.
        var similar = (await anonymous.GetFromJsonAsync<JsonElement[]>($"/api/works/{liked}/similar"))!;
        Assert.Equal([alike.ToString()], similar.Select(g => g.GetProperty("id").GetString()!).ToArray());
        Assert.Equal(1, similar[0].GetProperty("likes").GetInt32());
        Assert.Empty((await anonymous.GetFromJsonAsync<JsonElement[]>($"/api/works/{other}/similar"))!);
        await TeamPeople.AssertProblemAsync(await stranger.GetAsync($"/api/works/{secret}/similar"),
            HttpStatusCode.NotFound, "not-found");

        // Deleting the player's data takes their likes, and their part of each count.
        var deleted = await player.PostAsJsonAsync("/api/me/data/delete", new { confirm = "player@example.com" });
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(2, (await deleted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted")
            .GetProperty("likes").GetInt32());
        await using (var db = people.Db())
            Assert.Equal(["stranger-1"], await db.WorkLikes.Select(l => l.Subject).ToListAsync());
        Assert.Equal(1, (await anonymous.GetFromJsonAsync<JsonElement>($"/api/works/{liked}"))
            .GetProperty("likes").GetInt32());
    }
}
