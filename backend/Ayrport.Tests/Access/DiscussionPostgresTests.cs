using System.Net;
using System.Net.Http.Json;
using Ayrport.Application.Discussion;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Retention;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Access;

public sealed class DiscussionPostgresTests
{
    private static Task<TeamPeople> People(TimeProvider? clock = null) => TeamPeople.CreateAsync((connection, subject, claims) =>
        new AyrportApiFactory(new() { ["ConnectionStrings:Database"] = connection },
            configure: builder =>
            {
                builder.UseTestSubject(subject, claims);
                if (clock is not null) builder.ConfigureTestServices(services => services.AddSingleton(clock));
            }));

    private static async Task<(string Path, Guid Game, string Workspace)> Seed(TeamPeople people)
    {
        var workspace = await PlayableGames.PersonalAsync(people.As("publisher"));
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        return ($"/api/games/{game}/comments", game, workspace);
    }

    private static async Task<CommentView> Post(HttpClient client, string path, string text, Guid? replyTo = null)
    {
        var result = await client.PostAsJsonAsync(path,
            new { text, clientRequestId = Guid.NewGuid(), replyToId = replyTo });
        Assert.Equal(HttpStatusCode.Created, result.StatusCode);
        return (await result.Content.ReadFromJsonAsync<CommentView>())!;
    }

    [PostgresFact]
    public async Task WithdrawingDoesNotRestoreThePostingBudget()
    {
        var clock = new TestClock(DateTimeOffset.UtcNow);
        await using var people = await People(clock);
        var (path, _, _) = await Seed(people);
        var alice = people.As("alice", "alice@example.org");
        for (var i = 0; i < 5; i++)
        {
            var comment = await Post(alice, path, $"Comment {i}");
            Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync(path + "/" + comment.Id)).StatusCode);
        }
        await TeamPeople.AssertProblemAsync(await alice.PostAsJsonAsync(path, new { text = "Six", clientRequestId = Guid.NewGuid() }),
            HttpStatusCode.TooManyRequests, "comment-limit");
        clock.Advance(TimeSpan.FromMinutes(1));
        await Post(alice, path, "The next minute");
    }

    [PostgresFact]
    public async Task A_shared_thread_has_handles_keyset_pages_and_likes_with_no_cross_game_reads()
    {
        await using var people = await People();
        var (path, game, workspace) = await Seed(people);
        var alice = people.As("secret-1", "alice@example.org", name: "Private Alice");
        var bob = people.As("secret-2", "bob@example.org");
        var guest = people.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync(path, new { text = "No" })).StatusCode);
        var first = await Post(alice, path, "First");
        var second = await Post(bob, path, "Second");
        var reply = await Post(bob, path, "Reply", first.Id);
        var nested = await Post(alice, path, "Nested", reply.Id);
        Assert.Equal(people.Accounts.Handle("secret-1"), reply.ReplyTo!.Handle);
        Assert.Equal((people.Accounts.Handle("secret-1"), people.Accounts.Handle("secret-2")),
            (nested.Author!.Handle, nested.ReplyTo!.Handle));
        Assert.Equal(first.Id, nested.RootId);
        Assert.Equal(reply.Id, nested.ReplyToId);
        var page = (await guest.GetFromJsonAsync<CommentPage>(path + "?limit=1"))!;
        Assert.Equal(4, page.Comments);
        Assert.Equal(second.Id, Assert.Single(page.Items).Id);
        var next = (await guest.GetFromJsonAsync<CommentPage>(path + "?cursor=" + page.NextCursor))!;
        Assert.Equal(2, Assert.Single(next.Items).ReplyCount);
        var thread = path + "/" + first.Id + "/replies";
        var votes = path + "/" + nested.Id + "/like";
        foreach (var _ in Enumerable.Range(0, 2)) Assert.Equal(HttpStatusCode.OK, (await bob.PutAsync(votes, null)).StatusCode);
        var read = (await bob.GetFromJsonAsync<CommentPage>(thread))!;
        Assert.Equal([reply.Id, nested.Id], read.Items.Select(c => c.Id).ToArray());
        Assert.Equal(1, read.Items[1].Likes);
        Assert.True(read.Items[1].Liked);
        Assert.Null((await guest.GetFromJsonAsync<CommentPage>(thread))!.Items[1].Liked);
        Assert.DoesNotContain("secret-", await guest.GetStringAsync(thread));
        Assert.DoesNotContain("alice@example.org", await guest.GetStringAsync(thread));
        Assert.Equal(HttpStatusCode.OK, (await bob.DeleteAsync(votes)).StatusCode);
        await using var db = people.Db();
        var other = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var another = $"/api/games/{other}/comments";
        Assert.Equal(HttpStatusCode.NotFound, (await bob.PutAsync(another + "/" + nested.Id + "/like", null)).StatusCode);
        await TeamPeople.AssertProblemAsync(await bob.PostAsJsonAsync(another,
            new { text = "Cross game", clientRequestId = Guid.NewGuid(), replyToId = reply.Id }),
            HttpStatusCode.NotFound, "not-found");
        var totals = await new DiscussionStore(db, db.People(), TimeProvider.System).GetAsync([game, game, other], null, default);
        Assert.Equal(4, totals[game].Comments);
        Assert.Equal(0, totals[other].Comments);
        await db.Games.Where(g => g.Id == game).ExecuteUpdateAsync(q => q.SetProperty(g => g.Audience, GameAudience.Team));
        Assert.Equal(HttpStatusCode.NotFound, (await people.As("publisher").GetAsync(path)).StatusCode);
    }

    [PostgresFact]
    public async Task The_creator_can_hide_a_comment_and_an_authors_deletion_keeps_the_replies()
    {
        await using var people = await People();
        var (path, _, workspace) = await Seed(people);
        var alice = people.As("alice");
        var bob = people.As("bob");
        var owner = people.As("publisher");
        var root = await Post(alice, path, "A question");
        var reply = await Post(bob, path, "An answer", root.Id);
        var target = path + "/" + root.Id;
        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync(target)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.PutAsJsonAsync(target + "/visibility", new { hidden = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(target + "/visibility", new { hidden = true })).StatusCode);
        var hidden = Assert.Single((await bob.GetFromJsonAsync<CommentPage>(path))!.Items);
        Assert.Equal("hidden", hidden.State);
        Assert.Null(hidden.Text);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.PutAsync(target + "/like", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(target + "/visibility", new { hidden = false })).StatusCode);
        Assert.Equal("visible", Assert.Single((await bob.GetFromJsonAsync<CommentPage>(path))!.Items).State);
        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync(target)).StatusCode);
        var withdrawn = Assert.Single((await bob.GetFromJsonAsync<CommentPage>(path))!.Items);
        Assert.Equal(("withdrawn", (string?)null, 1), (withdrawn.State, withdrawn.Text, withdrawn.ReplyCount));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync(target + "/visibility", new { hidden = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await bob.DeleteAsync(path + "/" + reply.Id)).StatusCode);
        Assert.Empty((await bob.GetFromJsonAsync<CommentPage>(path))!.Items);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(path + "/settings", new { enabled = false })).StatusCode);
        Assert.False((await alice.GetFromJsonAsync<CommentPage>(path))!.Enabled);
        Assert.True((await owner.GetFromJsonAsync<CommentPage>(path))!.CanManage);
        await TeamPeople.AssertProblemAsync(await bob.PostAsJsonAsync(path,
            new { text = "Late", clientRequestId = Guid.NewGuid() }), HttpStatusCode.Conflict, "discussion-disabled");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(path + "/settings", new { enabled = true })).StatusCode);
        // The month's traffic is used up: nobody plays, and the conversation goes on.
        people.Accounts.Publish(workspace, limits: new() { ["monthly_delivery_mb"] = 0 });
        foreach (var hide in new[] { true, false })
            Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsJsonAsync(path + "/settings",
                new { enabled = !hide })).StatusCode);
        var own = await Post(alice, path, "Delete this");
        await Post(bob, path, "Keep this", own.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync(path + "/" + own.Id)).StatusCode);
        Assert.Equal("withdrawn", Assert.Single((await owner.GetFromJsonAsync<CommentPage>(path))!.Items).State);
    }

    [PostgresFact]
    public async Task Cross_replica_spam_controls_retries_and_account_erasure()
    {
        await using var people = await People();
        var (path, _, _) = await Seed(people);
        var a = people.As("alice", "alice@example.org");
        var b = people.As("alice", "alice@example.org");
        var bob = people.As("bob");
        var req = new { text = "One", clientRequestId = Guid.NewGuid() };
        var calls = await Task.WhenAll(a.PostAsJsonAsync(path, req), b.PostAsJsonAsync(path, req));
        Assert.Contains(calls, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Contains(calls, r => r.StatusCode == HttpStatusCode.OK);
        var root = (await calls[0].Content.ReadFromJsonAsync<CommentView>())!;
        var response = await Post(bob, path, "Keep this", root.Id);
        await a.PutAsync(path + "/" + response.Id + "/like", null);
        await bob.PutAsync(path + "/" + root.Id + "/like", null);
        await TeamPeople.AssertProblemAsync(await a.PostAsJsonAsync(path, req with { clientRequestId = Guid.NewGuid() }),
            HttpStatusCode.Conflict, "comment-conflict");
        await TeamPeople.AssertProblemAsync(await a.PostAsJsonAsync(path, req with { text = "  " }),
            HttpStatusCode.BadRequest, "invalid-request");
        for (var i = 0; i < 4; i++) await Post(a, path, "Post " + i);
        await TeamPeople.AssertProblemAsync(await b.PostAsJsonAsync(path,
            new { text = "Six", clientRequestId = Guid.NewGuid() }), HttpStatusCode.TooManyRequests, "comment-limit");
        Assert.Equal(HttpStatusCode.OK, (await a.PostAsJsonAsync("/api/me/data/delete", new { confirm = "alice@example.org" })).StatusCode);
        await using var db = people.Db();
        Assert.Empty(await db.Set<CommentLike>().ToListAsync());
        Assert.False(await db.Set<GameComment>().AnyAsync(c => c.AuthorSubject == "alice" || c.Body == "One"));
        var page = (await bob.GetFromJsonAsync<CommentPage>(path))!;
        Assert.Equal(1, page.Comments);
        Assert.Equal("withdrawn", Assert.Single(page.Items).State);
    }
}
