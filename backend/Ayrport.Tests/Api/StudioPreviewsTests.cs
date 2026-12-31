using System.Net;
using System.Net.Http.Json;
using Ayrport.Application.Previews;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>The previews of a title are in its file. An activation shows them, and Studio turns one off and on.</summary>
public sealed class StudioPreviewsTests
{
    [PostgresFact]
    public async Task Another_version_brings_its_previews_and_keeps_what_was_turned_off_seen_and_won()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var visitor = people.Anonymous();
        var workspace = people.Accounts.Team("studio", "maker");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
        async Task ActivateAsync(string version, bool rollBack, params WorkPreview[] previews)
        {
            var release = TestVersions.Release(id, TestVersions.Says(version: version) with { Previews = previews });
            db.WorkReleases.Add(release);
            await db.SaveChangesAsync();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.ActiveReleaseId, release.Id));
            await new WorkReleaseStore(db).ShowPreviewsAsync(id, release.Id, previews);
            await (rollBack ? transaction.RollbackAsync() : transaction.CommitAsync());
            db.ChangeTracker.Clear();
        }
        async Task<string> ShownAsync() => string.Join(", ", (await visitor.GetFromJsonAsync<ExploreCard[]>($"/api/works/{id}/previews"))!
            .Select(card => $"{card.Preview} {card.Title}").Order());

        var (tide, sail) = (TestVersions.Challenge("tide", "Tide"), TestVersions.Challenge("sail", "Sail"));
        await ActivateAsync("2.0.0", rollBack: true, tide);
        Assert.False(await db.Previews.AnyAsync());
        await ActivateAsync("2.0.0-b", rollBack: false, tide, sail);
        Assert.Equal("sail Sail, tide Tide", await ShownAsync());
        var before = await db.Previews.AsNoTracking().ToDictionaryAsync(p => p.Name, p => p.Id);
        Assert.True(await new PreviewStore(db).ShowAsync(id, "sail", shown: false, DateTimeOffset.UtcNow, default));
        Assert.Equal("tide Tide", await ShownAsync());

        // The same names are the same previews, also as another kind, and what the version doesn't have is gone while it is active.
        await ActivateAsync("3.0.0", rollBack: false, sail, TestVersions.Excerpt("tide", "High tide"),
            TestVersions.Challenge("new", "New"));
        Assert.Equal("new New, tide High tide", await ShownAsync());
        Assert.Equal(before, await db.Previews.Where(p => p.Name != "new").ToDictionaryAsync(p => p.Name, p => p.Id));
        await ActivateAsync("4.0.0", rollBack: false);
        Assert.Equal("", await ShownAsync());
        Assert.Equal(3, await db.Previews.CountAsync());
        await ActivateAsync("5.0.0", rollBack: false, tide, sail);
        Assert.Equal("tide Tide", await ShownAsync());
    }

    [PostgresFact]
    public async Task Who_may_publish_turns_a_preview_of_the_active_version_off_and_on()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var visitor = people.Anonymous();
        using var editor = people.As("editor");
        using var viewer = people.As("viewer");
        var workspace = people.Accounts.Team("studio", "maker", ("editor", WorkspaceRole.Member), ("viewer", WorkspaceRole.Viewer));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public,
            change: says => says with { Previews = [TestVersions.Challenge(), TestVersions.Excerpt()] });
        var path = $"/api/workspaces/{workspace}/works/{id}/previews";
        Task<HttpResponseMessage> TurnAsync(HttpClient client, bool shown, string preview = "five", string? at = null) =>
            client.PutAsJsonAsync($"{at ?? path}/{preview}", new { shown });
        async Task<int> CardsAsync() => (await visitor.GetFromJsonAsync<ExploreCard[]>($"/api/works/{id}/previews"))!.Length;

        Assert.Equal([new("five", "challenge", "Five", "Tap five stars", 10, true), new("sample", "excerpt", "Sample", null, 15, true)],
            (await editor.GetFromJsonAsync<StudioPreviewView[]>(path))!);
        using (var off = await TurnAsync(editor, shown: false))
            Assert.False((await off.Content.ReadFromJsonAsync<StudioPreviewView>())!.Shown);
        Assert.Equal(1, await CardsAsync());
        Assert.Equal([false, true], (await editor.GetFromJsonAsync<StudioPreviewView[]>(path))!.Select(one => one.Shown));
        Assert.Equal(HttpStatusCode.NotFound, (await LaunchedWork.AskAsync(visitor, id, new { preview = "five" })).StatusCode);

        await TeamPeople.AssertProblemAsync(await TurnAsync(viewer, shown: true), HttpStatusCode.Forbidden, "publisher-role-required");
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TurnAsync(visitor, shown: true)).StatusCode);
        using var stranger = people.As("stranger");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await TurnAsync(stranger, shown: true)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await TurnAsync(editor, shown: true, "missing")).StatusCode);
        // The title isn't in the workspace of the address.
        Assert.Equal(HttpStatusCode.NotFound,
            (await TurnAsync(stranger, shown: true, at: path.Replace(workspace, people.Accounts.Personal("stranger")))).StatusCode);
        Assert.Equal(1, await CardsAsync());

        // A key that only writes may change what nobody sees yet.
        await using var host = new AyrportApiFactory(
            new() { ["ConnectionStrings:Database"] = people.ConnectionString }) { Accounts = people.Accounts };
        using var reader = host.ClientFor(await TestKeys.MakeAsync(people.As("maker"), workspace, AgentScopes.Read));
        using var writer = host.ClientFor(await TestKeys.MakeAsync(people.As("maker"), workspace, AgentScopes.Read, AgentScopes.Write));
        Assert.Equal(2, (await reader.GetFromJsonAsync<StudioPreviewView[]>(path))!.Length);
        Assert.Equal(HttpStatusCode.Forbidden, (await TurnAsync(reader, shown: true)).StatusCode);
        Assert.False((await TurnAsync(writer, shown: true)).IsSuccessStatusCode);
        Assert.Equal(1, await CardsAsync());
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.IsPublished, false));
        Assert.Equal(HttpStatusCode.OK, (await TurnAsync(writer, shown: true)).StatusCode);
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.IsPublished, true));
        Assert.Equal(2, await CardsAsync());

        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.HiddenAt, DateTimeOffset.UtcNow));
        Assert.False((await TurnAsync(editor, shown: false)).IsSuccessStatusCode);
        Assert.False(await db.Previews.AnyAsync(p => p.HiddenAt != null));
    }
}
