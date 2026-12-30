using System.Net;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

public sealed partial class AdministrationEndpointsTests
{
    [PostgresFact]
    public async Task A_reported_copy_resolves_its_source_family_without_exposing_private_work()
    {
        await using var people = await StartAsync();
        using var client = people.Anonymous();
        await using var db = people.Db();
        var workspace = people.Accounts.Team("copies", "editor");
        var source = Guid.NewGuid();
        var copy = await PlayableGames.SeedAsync(db, workspace, GameAudience.Private, title: "Private adaptation");
        db.RemixCopies.Add(new RemixCopy
        {
            GameId = copy, SourceGameId = source, WorkspaceId = workspace, ReleaseId = Guid.NewGuid(),
            GrantId = Guid.NewGuid(), RequestId = Guid.NewGuid(), Grantor = "private-owner", Recipient = "private-editor",
            Terms = "Terms", TermsVersion = "v1", Digest = new string('b', 64),
            Credit = "Required credit", Components = ["levels"], CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        Assert.Empty((await ListAsync(client, "?view=remixes")).Items);
        foreach (var query in new[] { source.ToString(), $"title-{copy:N}" })
        {
            var row = Assert.Single((await ListAsync(client, "?view=remixes&q=" + query)).Items);
            Assert.Equal(copy, row.Id);
            Assert.Equal("Required credit", row.Values["maker"]);
            Assert.Contains(source.ToString(), row.Values["status"]);
            Assert.DoesNotContain("Private adaptation", row.Values.Values);
            Assert.Empty(row.Actions);
        }
    }

    private const string Retired = "?view=retired";

    [PostgresFact]
    public async Task Permanent_retirement_after_unpublishing_is_private_and_has_no_actions()
    {
        await using var people = await StartAsync();
        using var client = people.Anonymous();
        await using var db = people.Db();
        var workspace = people.Accounts.Team("works", "editor");
        var title = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Saved name");
        var hidden = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var replaced = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var now = new DateTimeOffset(2026, 12, 30, 12, 30, 0, TimeSpan.Zero);
        await db.Games.ExecuteUpdateAsync(set => set.SetProperty(g => g.CreatorProduct, Instance)
            .SetProperty(g => g.CreatorSale, true));
        await db.Games.Where(g => g.Id == hidden).ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, now));
        await db.Games.Where(g => g.Id == replaced).ExecuteUpdateAsync(set =>
            set.SetProperty(g => g.ActiveReleaseId, Guid.NewGuid()).SetProperty(g => g.LiveTitle, "New edition"));
        await db.Games.Where(g => g.Id == title).ExecuteUpdateAsync(set => set.SetProperty(g => g.IsPublished, false)
            .SetProperty(g => g.LiveTitle, "Saved name").SetProperty(g => g.IsFeatured, true)
            .SetProperty(g => g.CreatorSale, false).SetProperty(g => g.CreatorTips, true));
        db.GameSaves.Add(new GameSaveRecord
        {
            GameId = title, Subject = "player", Slot = "main", DataJson = "{}", Revision = Guid.NewGuid(), UpdatedAt = now
        });
        await db.SaveChangesAsync();
        Assert.Empty((await ListAsync(client, Retired)).Items);
        Assert.True(await new GameRetirement(db).RetireAsync(title, now));
        Assert.Empty((await ListAsync(client)).Items);
        Assert.Empty((await ListAsync(client, "?view=featured")).Items);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Titles + Retired)).StatusCode);
        foreach (var denied in new[] { Request(Titles + Retired, "titles.feature"),
            Request(Titles + Retired, "titles.read", subject: "legacy"), Request(Titles + Retired, "titles.read", pinManifest: false) })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(denied)).StatusCode);
        var result = Assert.Single((await ListAsync(client, Retired)).Items);
        Assert.Equal(title, result.Id);
        Assert.Empty(result.Actions);
        Assert.Equal(4, result.Values.Count);
        Assert.Equal($"ayrport title-{title:N}", result.Values["title"]);
        Assert.Equal("2026-12-30T12:30:00.0000000Z", result.Values["retiredAt"]);
        Assert.Empty(result.Values["maker"]);
        Assert.Empty(result.Values["status"]);
        foreach (var action in new[] { "feature", "unfeature" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Select(result, Guid.NewGuid(), action))).StatusCode);
        Assert.Equal(0, await db.FeatureReceipts.CountAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/games/{title}")).StatusCode);
    }

    [PostgresFact]
    public async Task Workspace_erasure_keeps_the_original_date_and_pages_only_published_creator_titles_for_this_instance()
    {
        await using var people = await StartAsync();
        using var client = people.Anonymous();
        await using var db = people.Db();
        var workspace = people.Accounts.Team("works", "editor");
        var earlier = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var peers = new List<Guid>();
        for (var i = 0; i < 26; i++) peers.Add(await PlayableGames.SeedAsync(db, workspace, GameAudience.Public));
        await PlayableGames.SeedAsync(db, workspace, GameAudience.Private, published: false);
        await db.Games.ExecuteUpdateAsync(set => set.SetProperty(g => g.CreatorProduct, Instance).SetProperty(g => g.CreatorSale, true));
        var other = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        await db.Games.Where(g => g.Id == other).ExecuteUpdateAsync(set => set.SetProperty(g => g.CreatorProduct, "other"));
        await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var at = new DateTimeOffset(2026, 12, 30, 12, 30, 0, TimeSpan.Zero);
        Assert.True(await new GameRetirement(db).RetireAsync(earlier, at.AddDays(-1)));
        await GameTakedown.EraseWorkspaceAsync(db, workspace, at, default);
        var first = await ListAsync(client, Retired);
        Assert.Equal(25, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        await GameTakedown.EraseWorkspaceAsync(db, workspace, at.AddDays(1), default);
        var last = await ListAsync(client, $"{Retired}&cursor={first.NextCursor}");
        Assert.Null(last.NextCursor);
        Assert.Equal(peers.OrderDescending().Append(earlier), first.Items.Concat(last.Items).Select(i => i.Id));
        Assert.Equal("2026-12-29T12:30:00.0000000Z", last.Items[^1].Values["retiredAt"]);
        foreach (var term in new[] { $"{earlier:D}", $"title-{earlier:N}", $"ayrport%20title-{earlier:N}" })
            Assert.Equal(earlier, Assert.Single((await ListAsync(client, $"{Retired}&q={term}")).Items).Id);
        foreach (var term in new[] { "name", $"other%20title-{earlier:N}", $"{other:D}" })
            Assert.Empty((await ListAsync(client, $"{Retired}&q={term}")).Items);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.SendAsync(Request(Titles + Retired + "&cursor=bad", "titles.read"))).StatusCode);
    }
}
