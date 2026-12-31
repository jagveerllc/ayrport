using System.Net;
using System.Net.Http.Json;
using Ayrport.Application.Delivery;
using Ayrport.Application.Players;
using Ayrport.Application.Previews;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>Which previews the feed has, for whom, and what goes when a title or a person goes.</summary>
public sealed class ExploreFeedTests
{
    [PostgresFact]
    public async Task Explore_shuffles_only_open_titles_in_rounds_and_checks_every_page()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var owner = people.As("owner");
        using var visitor = people.Anonymous();
        var workspace = people.Accounts.Team("shuffle-team", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        async Task<Guid> SeedAsync(WorkAudience audience, bool published = true)
        {
            var id = await PlayableWorks.SeedAsync(db, workspace, audience, published, change: says => says with
            {
                Previews = [TestVersions.Challenge("first"), TestVersions.Challenge("second"), TestVersions.Challenge("off")]
            });
            await db.Previews.Where(p => p.Name == "off").ExecuteUpdateAsync(
                set => set.SetProperty(p => p.HiddenAt, DateTimeOffset.UtcNow));
            return id;
        }
        Guid[] eligible = [await SeedAsync(WorkAudience.Public), await SeedAsync(WorkAudience.Public)];
        foreach (var closed in new[]
        {
            await SeedAsync(WorkAudience.Private), await SeedAsync(WorkAudience.Team), await SeedAsync(WorkAudience.Public, published: false)
        })
            Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/works/{closed}/previews")).StatusCode);

        var cards = new List<ExploreCard>();
        string? cursor = null;
        for (var i = 0; i < 4; i++)
        {
            var page = await visitor.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?limit=1" +
                (cursor is null ? "" : $"&cursor={cursor}"));
            var card = Assert.Single(page!.Items);
            Assert.Contains(card.WorkId, eligible);
            Assert.Contains(card.Preview, new[] { "first", "second" });
            Assert.Equal("challenge", card.Mode);
            Assert.Null(card.Liked);
            cards.Add(card);
            cursor = page.NextCursor;
            Assert.Equal(i == 3, cursor is null);
        }
        Assert.Equal(4, cards.Select(c => c.PreviewId).Distinct().Count());
        Assert.NotEqual(cards[0].WorkId, cards[1].WorkId);
        Assert.NotEqual(cards[2].WorkId, cards[3].WorkId);
        await TeamPeople.AssertProblemAsync(await visitor.GetAsync("/api/explore?cursor=bad"),
            HttpStatusCode.BadRequest, "invalid-request");

        var daily = (await visitor.GetFromJsonAsync<DailyChallenge>("/api/explore/daily"))!;
        Assert.Contains(daily.Challenge!.WorkId, eligible);
        var again = (await owner.GetFromJsonAsync<DailyChallenge>("/api/explore/daily"))!;
        Assert.Equal((daily.Day, daily.Challenge.PreviewId), (again.Day, again.Challenge!.PreviewId));
        // The rest of that day has another one when its work is gone.
        eligible = [.. eligible.OrderBy(id => id != daily.Challenge.WorkId)];
        await db.Works.Where(w => w.Id == eligible[0]).ExecuteUpdateAsync(set => set.SetProperty(w => w.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Equal(eligible[1], (await visitor.GetFromJsonAsync<DailyChallenge>("/api/explore/daily"))!.Challenge!.WorkId);
        var remaining = await owner.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore");
        Assert.Equal(2, remaining!.Items.Count);
        Assert.All(remaining.Items, c => Assert.Equal(eligible[1], c.WorkId));
        people.Accounts.Publishing(workspace, p => p with { Suspended = true });
        Assert.Empty((await visitor.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore"))!.Items);
    }

    [PostgresFact]
    public async Task A_card_has_the_titles_numbers_and_goes_with_the_month_the_title_and_the_person()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var player = people.As("reader");
        using var visitor = people.Anonymous();
        var workspace = people.Accounts.Team("storage-team", "owner");
        people.Accounts.Publish(workspace, limits: new() { ["monthly_delivery_mb"] = 1 });
        await using var db = people.Db();
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public,
            change: says => says with { Previews = [TestVersions.Challenge()] });
        var preview = await db.Previews.Select(p => p.Id).SingleAsync();
        var release = await db.WorkReleases.Select(r => r.Id).SingleAsync();
        var now = DateTimeOffset.UtcNow;
        await db.KnowAsync("ws_other", "other");
        foreach (var subject in new[] { "reader", "other" })
        {
            db.PreviewCompletions.Add(new() { WorkId = work, PreviewId = preview, Subject = subject, CompletedAt = now });
            db.WorkLaunches.Add(new()
            {
                Id = Guid.NewGuid(), WorkId = work, ReleaseId = release, Preview = "five",
                Subject = subject, TicketHash = LaunchTokens.Hash(subject),
                TicketExpiresAt = now.AddMinutes(1)
            });
            db.Set<WorkComment>().Add(new() { WorkId = work, Id = Guid.NewGuid(),
                AuthorSubject = subject, Body = "Hi", State = "visible", CreatedAt = now });
            db.WorkLikes.Add(new() { WorkId = work, Subject = subject, CreatedAt = now });
        }
        await db.SaveChangesAsync();
        var card = Assert.Single((await player.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore"))!.Items);
        Assert.True(card is { Completed: true, Liked: true, Counts: { Likes: 2, Comments: 2 } });
        await new PlayerDataEraser(db).EraseAsync(new PlayerDataScope("reader", null));
        Assert.Equal("other", (await db.PreviewCompletions.SingleAsync()).Subject);
        Assert.Equal("other", (await db.WorkLaunches.SingleAsync()).Subject);
        Assert.Equal("other", (await db.Set<WorkComment>().SingleAsync(c => c.Body != null)).AuthorSubject);

        db.Downloads.Add(TestDownloads.Of(workspace, 1024 * 1024, now));
        await db.SaveChangesAsync();
        Assert.Empty((await visitor.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore"))!.Items);
        Assert.True(await new WorkRetirement(db).RetireAsync(work, now));
        Assert.False(await db.WorkLaunches.AnyAsync());
        Assert.False(await db.Previews.AnyAsync());
        Assert.False(await db.PreviewCompletions.AnyAsync());
        Assert.False(await db.Set<WorkComment>().AnyAsync());
    }
}
