using System.Net;
using System.Net.Http.Json;
using Ayrport.Application.Previews;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

/// <summary>What a person chooses for their feed: its order, and what it leaves out.</summary>
public sealed class ExploreChoiceTests
{
    private static async Task<Guid> PreviewAsync(AyrportDbContext db, string workspace, string title, int daysOld = 100, params string[] labels)
    {
        var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: title);
        var work = db.Works.Local.Single(g => g.Id == id);
        work.FirstPublishedAt = DateTimeOffset.UtcNow.AddDays(-daysOld);
        work.Labels = labels;
        work.GoLive();
        var release = db.WorkReleases.Local.Single(r => r.Id == work.ActiveReleaseId);
        PreviewFixtures.AddPreviews(db, release, new("view", ["art"], [], [], [new("sample", "view", title, 15)]));
        var sample = db.Set<ReleasePreviewRecord>().Local.Single(d => d.ReleaseId == release.Id);
        var slot = new PreviewRecord
        {
            Id = Guid.NewGuid(), WorkId = id, Slug = sample.Slug, Slot = 1,
            CreatedAt = DateTimeOffset.UtcNow, StateToken = Guid.NewGuid()
        };
        var revision = new PreviewRevisionRecord
        {
            Id = Guid.NewGuid(), ReleaseId = release.Id, PreviewId = slot.Id, Title = sample.Title,
            Objective = sample.Objective, DurationSeconds = sample.DurationSeconds, Sha256 = sample.Sha256,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.Previews.Add(slot);
        db.PreviewRevisions.Add(revision);
        await db.SaveChangesAsync();
        slot.ActiveRevisionId = revision.Id;
        await db.SaveChangesAsync();
        return id;
    }

    private static string Workspace(TeamPeople people, string name = "makers")
    {
        var workspace = people.Accounts.Team(name, "maker");
        people.Accounts.Publish(workspace);
        return workspace;
    }

    private static void Like(AyrportDbContext db, Guid title, string subject, int daysAgo = 1) =>
        db.WorkLikes.Add(new() { WorkId = title, Subject = subject, CreatedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo) });

    /// <summary>The feed from its start to its end.</summary>
    private static async Task<List<ExploreCard>> FeedAsync(HttpClient client, string query = "", Func<ExploreCard, Task>? seen = null,
        int limit = 20)
    {
        var cards = new List<ExploreCard>();
        string? cursor = null;
        do
        {
            var page = (await client.GetFromJsonAsync<ListPage<ExploreCard>>($"/api/explore?limit={limit}&{query}" +
                (cursor is null ? "" : "&cursor=" + cursor)))!;
            foreach (var card in page.Items)
            {
                cards.Add(card);
                if (seen is not null) await seen(card);
            }
            Assert.True(cards.Count <= 100);
            cursor = page.NextCursor;
        } while (cursor is not null);
        return cards;
    }

    private static async Task<Guid[]> IdsAsync(HttpClient client, string query = "") =>
        [.. (await FeedAsync(client, query)).Select(card => card.WorkId)];

    [PostgresFact]
    public async Task Trending_starts_with_what_the_week_liked_and_played_and_leaves_one_card_in_five_to_chance()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var guest = people.Anonymous();
        var workspace = Workspace(people);
        await using var db = people.Db();
        var quiet = new List<Guid>();
        for (var n = 0; n < 17; n++) quiet.Add(await PreviewAsync(db, workspace, $"Quiet {n}"));
        var (liked, played, visited) =
            (await PreviewAsync(db, workspace, "Liked"), await PreviewAsync(db, workspace, "Played"), await PreviewAsync(db, workspace, "Visited"));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        for (var n = 0; n < 60; n++)
        {
            Like(db, liked, $"fan-{n}");
            db.WorkDayPlayers.Add(new() { WorkId = played, Day = today.AddDays(-3), SubjectHash = $"{n:D64}" });
            // The same people on another day are no more people, and what is long ago doesn't count.
            db.WorkDayPlayers.Add(new() { WorkId = played, Day = today.AddDays(-2), SubjectHash = $"{n:D64}" });
            Like(db, quiet[0], $"fan-{n}", daysAgo: 8);
            db.WorkDayPlayers.Add(new() { WorkId = quiet[1], Day = today.AddDays(-8), SubjectHash = $"{n:D64}" });
            // Today counts tomorrow, so that nobody's play moves a feed that is being read.
            db.WorkDayPlayers.Add(new() { WorkId = quiet[2], Day = today, SubjectHash = $"{n:D64}" });
        }
        db.WorkPlayDays.Add(new() { WorkId = visited, Day = today.AddDays(-1), Plays = 5000 });
        await db.SaveChangesAsync();

        var chances = new HashSet<Guid>();
        for (var start = 0; start < 8; start++)
        {
            var feed = await IdsAsync(guest, "sort=trending");
            Assert.Equivalent(quiet.Concat([liked, played, visited]), feed, strict: true);
            Assert.Equivalent(new[] { liked, played, visited }, feed.Take(3), strict: true);
            chances.UnionWith(feed.Skip(3).Take(2));
        }
        Assert.True(chances.Count > 4);

        // The order that nobody chose gives no title an advantage.
        var first = new HashSet<Guid>();
        for (var start = 0; start < 12; start++) first.UnionWith((await IdsAsync(guest)).Take(3));
        Assert.True(first.Count > 6);
    }

    [PostgresFact]
    public async Task Experimental_starts_with_new_titles_and_those_that_nobody_knows()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var guest = people.Anonymous();
        var workspace = Workspace(people);
        await using var db = people.Db();
        for (var n = 0; n < 8; n++)
        {
            var known = await PreviewAsync(db, workspace, $"Known {n}", daysOld: 1);
            for (var fan = 0; fan < 40; fan++) Like(db, known, $"fan-{fan}");
        }
        await db.SaveChangesAsync();
        var (fresh, forgotten) = (await PreviewAsync(db, workspace, "Fresh", daysOld: 0), await PreviewAsync(db, workspace, "Forgotten", daysOld: 400));
        var places = new List<(int Fresh, int Forgotten)>();
        for (var start = 0; start < 24; start++)
        {
            var feed = await IdsAsync(guest, "sort=experimental");
            Assert.Equal(10, feed.Distinct().Count());
            places.Add((Array.IndexOf(feed, fresh), Array.IndexOf(feed, forgotten)));
        }
        Assert.True(places.Count(p => p.Fresh < 2 && p.Forgotten < 2) > 18);
        Assert.True(places.Count(p => p.Fresh < p.Forgotten) > 10);
    }

    [PostgresFact]
    public async Task Personalized_goes_by_labels_and_follows_and_is_Trending_until_there_is_enough_to_go_by()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var guest = people.Anonymous();
        using var reader = people.As("reader");
        var workspace = Workspace(people);
        await using var db = people.Db();
        await db.KnowAsync("ws_reader", "reader");
        var calm = new List<Guid>();
        for (var n = 0; n < 5; n++) calm.Add(await PreviewAsync(db, workspace, $"Calm {n}", 100, "mood:calm", "form:haiku"));
        for (var n = 0; n < 6; n++) await PreviewAsync(db, workspace, $"Wild {n}", 100, "mood:wild", "rhymes:false");
        var popular = await PreviewAsync(db, workspace, "Popular", 100, "mood:wild");
        for (var n = 0; n < 5; n++) Like(db, popular, $"fan-{n}");
        Like(db, calm[0], "reader", daysAgo: 8);
        db.Add(new BookmarkRecord { Owner = "reader", WorkId = calm[1], SavedAt = DateTimeOffset.UtcNow.AddDays(-1) });
        await db.SaveChangesAsync();
        // Two titles say too little.
        for (var start = 0; start < 5; start++)
            Assert.Equal(popular, (await IdsAsync(reader, "sort=personalized"))[0]);
        db.PlayerRecentWorks.Add(new()
        {
            Subject = "reader", WorkId = calm[2], LastPlayedAt = DateTimeOffset.UtcNow.AddDays(-1), Plays = 1
        });
        await db.SaveChangesAsync();
        // What they know already gets no advantage, but nothing is missing. It is a draw: about one feed in a hundred has the popular title among
        // the first two.
        var suited = 0;
        for (var start = 0; start < 10; start++)
        {
            var feed = await IdsAsync(reader, "sort=personalized");
            Assert.Equal(12, feed.Distinct().Count());
            if (feed.Take(2).ToHashSet().SetEquals([calm[3], calm[4]])) suited++;
            Assert.Equal(popular, (await IdsAsync(guest, "sort=personalized"))[0]);
        }
        Assert.True(suited > 6);

        for (var n = 0; n < 6; n++) await PreviewAsync(db, workspace, $"Loud {n}", 100, "mood:loud", "form:haiku");
        var followed = Workspace(people, "poets");
        var theirs = await PreviewAsync(db, followed, "Theirs");
        await db.RelateAsync("ws_reader", RelationKinds.Follow, followed);
        var taste = await people.Services.CreateScope().ServiceProvider.GetRequiredService<IFeedTaste>()
            .ReadAsync("reader", DateTimeOffset.UtcNow, default);
        Assert.Equal(0.5, taste[theirs], 3);
        Assert.InRange(taste[calm[3]], 0.9, 1.0001);
        // The common form counts for less than the mood.
        Assert.InRange(taste.Where(t => t.Key != theirs && !calm.Contains(t.Key)).Max(t => t.Value), 0.01, 0.5);
        Assert.DoesNotContain(calm[0], taste);
        Assert.DoesNotContain(popular, taste);
    }

    [PostgresFact]
    public async Task A_feed_keeps_its_order_while_the_person_likes_wins_and_sees()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var reader = people.As("reader");
        var workspace = Workspace(people);
        await using var db = people.Db();
        await db.KnowAsync("ws_reader", "reader");
        var titles = new List<Guid>();
        for (var n = 0; n < 12; n++) titles.Add(await PreviewAsync(db, workspace, $"Tide {n}", n, "mood:calm"));
        foreach (var known in titles.Take(3)) Like(db, known, "reader");
        await db.SaveChangesAsync();
        foreach (var sort in FeedSorts.All)
        {
            var feed = await FeedAsync(reader, $"sort={sort}&hide=seen,won", async card =>
            {
                Assert.Equal(HttpStatusCode.NoContent, (await reader.PutAsync($"/api/explore/seen/{card.PreviewId}", null)).StatusCode);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO "WorkLikes" ("WorkId", "Subject", "CreatedAt") VALUES ({card.WorkId}, 'reader', now())
                    ON CONFLICT DO NOTHING
                    """);
            }, limit: 3);
            Assert.Equivalent(titles, feed.Select(card => card.WorkId), strict: true);
            Assert.Empty(await FeedAsync(reader, $"sort={sort}&hide=seen"));
            Assert.Equal(12, (await FeedAsync(reader, $"sort={sort}")).Count);
            Assert.Equal(HttpStatusCode.NoContent, (await reader.DeleteAsync("/api/explore/seen")).StatusCode);
            await db.WorkLikes.Where(l => !titles.Take(3).Contains(l.WorkId)).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task Seen_cards_and_followed_creators_are_a_persons_own()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var guest = people.Anonymous();
        using var reader = people.As("reader");
        using var other = people.As("other");
        var (makers, poets) = (Workspace(people), Workspace(people, "poets"));
        await using var db = people.Db();
        await db.KnowAsync("ws_reader", "reader");
        await db.KnowAsync("ws_other", "other");
        var (first, second, theirs) =
            (await PreviewAsync(db, makers, "First"), await PreviewAsync(db, makers, "Second"), await PreviewAsync(db, poets, "Theirs"));

        Assert.Empty(await IdsAsync(reader, "following=true"));
        await db.RelateAsync("ws_reader", RelationKinds.Follow, poets);
        Assert.Equal([theirs], await IdsAsync(reader, "following=true"));
        Assert.Empty(await IdsAsync(other, "following=true"));
        Assert.Empty(await IdsAsync(guest, "following=true"));

        async Task SeeAsync(HttpClient client, Guid card, HttpStatusCode expected = HttpStatusCode.NoContent) =>
            Assert.Equal(expected, (await client.PutAsync($"/api/explore/seen/{card}", null)).StatusCode);
        var preview = await db.Previews.Where(t => t.WorkId == first).Select(t => t.Id).SingleAsync();
        await SeeAsync(reader, preview);
        await SeeAsync(reader, preview);
        await SeeAsync(reader, first);
        await SeeAsync(reader, Guid.NewGuid());
        await SeeAsync(guest, first, HttpStatusCode.Unauthorized);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.DeleteAsync("/api/explore/seen")).StatusCode);
        var kept = Assert.Single(await db.SeenCards.AsNoTracking().ToListAsync());
        Assert.Equal(("reader", preview, first), (kept.Subject, kept.CardId, kept.WorkId));
        Assert.Equivalent(new[] { second, theirs }, await IdsAsync(reader, "hide=seen"), strict: true);
        Assert.Equal(3, (await IdsAsync(reader)).Length);
        Assert.Equal(3, (await IdsAsync(other, "hide=seen")).Length);
        Assert.Equal(3, (await IdsAsync(guest, "hide=seen,won")).Length);
        await reader.DeleteAsync("/api/explore/seen");
        Assert.Equal(3, (await IdsAsync(reader, "hide=seen")).Length);
    }
}
