using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
        var active = (await db.Works.AsNoTracking().SingleAsync(w => w.Id == id)).ActiveReleaseId!.Value;
        await new PreviewStore(db).ShowAsync(id, active, sail, shown: false, DateTimeOffset.UtcNow, default);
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
    public async Task Editors_look_at_a_version_and_turn_its_previews_off_before_anybody_else_gets_it()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var visitor = people.Anonymous();
        using var maker = people.As("maker");
        var workspace = people.Accounts.Team("studio", "maker");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var (id, other) = (Guid.NewGuid(), await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public));
        db.Works.Add(TestVersions.Work(workspace, id: id));
        await db.SaveChangesAsync();
        var path = $"/api/workspaces/{workspace}/works/{id}";
        async Task<Guid> AddAsync(string version, string board, params string[] previews)
        {
            var release = TestVersions.Release(id, TestVersions.Says(version: version) with
            {
                Previews = [.. previews.Select(name => TestVersions.Challenge(name, name))],
                Boards = [new(board, board, "highest", "number")],
                Achievements = [new(board, board, "", Hidden: false)]
            });
            db.WorkReleases.Add(release);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return release.Id;
        }
        async Task<string> SaysAsync(string query = "")
        {
            var said = (await maker.GetFromJsonAsync<StudioPreviewView[]>($"{path}/previews{query}"))!
                .Select(one => one.Shown ? one.Preview : $"({one.Preview})").ToList();
            foreach (var (list, name) in new[] { ("boards", "board"), ("achievements", "id") })
                said.AddRange((await maker.GetFromJsonAsync<JsonElement[]>($"{path}/{list}{query}"))!
                    .Select(one => one.GetProperty(name).GetString()!));
            return string.Join(" ", said);
        }
        Task<HttpResponseMessage> TurnAsync(string preview, bool shown, string query = "") =>
            maker.PutAsJsonAsync($"{path}/previews/{preview}{query}", new { shown });
        async Task<bool> HasVersionAsync() =>
            (await maker.GetFromJsonAsync<JsonElement>(path)).GetProperty("hasVersion").GetBoolean();

        // Nothing yet, then a checked version that nobody can open but its editors.
        Assert.Equal("", await SaysAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await TurnAsync("tide", shown: false)).StatusCode);
        Assert.False(await HasVersionAsync());
        var first = await AddAsync("1.0.0", "coins", "tide", "sail");
        Assert.True(await HasVersionAsync());
        Assert.Equal("tide sail coins coins", await SaysAsync());
        Assert.Equal(HttpStatusCode.OK, (await TurnAsync("sail", shown: false)).StatusCode);
        Assert.Equal("tide (sail) coins coins", await SaysAsync($"?release={first}"));

        // It becomes public, and the one that was turned off stays so.
        await db.Works.Where(w => w.Id == id).ExecuteUpdateAsync(set => set.SetProperty(w => w.ActiveReleaseId, first)
            .SetProperty(w => w.IsPublished, true).SetProperty(w => w.Audience, WorkAudience.Public));
        await new WorkReleaseStore(db).ShowPreviewsAsync(id, first, [TestVersions.Challenge("tide"), TestVersions.Challenge("sail")]);
        Assert.Equal("tide", Assert.Single((await visitor.GetFromJsonAsync<ExploreCard[]>($"/api/works/{id}/previews"))!).Preview);

        // The next version, while the first one is out. Without a choice Studio is about what people get.
        var second = await AddAsync("2.0.0", "gems", "sail", "storm");
        Assert.Equal("tide (sail) coins coins", await SaysAsync());
        Assert.Equal("(sail) storm gems gems", await SaysAsync($"?release={second}"));
        Assert.Equal(HttpStatusCode.NotFound, (await TurnAsync("storm", shown: false)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TurnAsync("storm", shown: false, $"?release={second}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TurnAsync("sail", shown: true, $"?release={second}")).StatusCode);
        Assert.Equal("sail (storm) gems gems", await SaysAsync($"?release={second}"));
        Assert.Equal(["tide", "sail"], (await visitor.GetFromJsonAsync<ExploreCard[]>($"/api/works/{id}/previews"))!.Select(card => card.Preview));

        // Another title's version, and one that didn't pass.
        var foreign = (await db.Works.AsNoTracking().SingleAsync(w => w.Id == other)).ActiveReleaseId;
        await db.WorkReleases.Where(r => r.Id == second).ExecuteUpdateAsync(set => set.SetProperty(r => r.IsValidated, false));
        foreach (var list in new[] { "previews", "boards", "achievements" })
            foreach (var version in new[] { foreign, second, Guid.NewGuid() })
                await TeamPeople.AssertProblemAsync(await maker.GetAsync($"{path}/{list}?release={version}"),
                    HttpStatusCode.NotFound, "release-not-found");
        await TeamPeople.AssertProblemAsync(await TurnAsync("sail", shown: false, $"?release={second}"),
            HttpStatusCode.NotFound, "release-not-found");
    }

    [PostgresFact]
    public async Task A_title_shows_its_previews_in_the_order_of_its_file()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var visitor = people.Anonymous();
        var workspace = people.Accounts.Team("studio", "maker");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        string[] names = [.. Enumerable.Range(0, 24).Select(n => $"p{(n * 7) % 24}")];
        var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public,
            change: says => says with { Previews = [.. names.Select(name => TestVersions.Excerpt(name))] });

        Assert.Equal(names, (await visitor.GetFromJsonAsync<ExploreCard[]>($"/api/works/{id}/previews"))!.Select(card => card.Preview));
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
