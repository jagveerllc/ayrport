using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Common;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using static Ayrport.Tests.Media.WorkMediaApi;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Publishing;

/// <summary>Public listings and their player-visible details through the API on PostgreSQL.</summary>
public sealed class LiveDetailsPostgresTests
{
    private static async Task<string> VersionAsync(WorkMediaApi api, string path, string subject = Owner)
    {
        using var response = await api.GetAsync(path, subject);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("stateToken").GetString()!;
    }

    [PostgresFact]
    public async Task A_stale_edit_cannot_restore_team_access_or_overwrite_the_listing()
    {
        await using var api = await StartAsync();
        var id = await api.CreateWorkAsync(WorkAudience.Team, published: true);
        var studio = $"/api/workspaces/{api.WorkspaceId}/works/{id}";
        const string editor = "second-publisher";
        api.Accounts.Join(api.WorkspaceId, editor, WorkspaceRole.Member);

        var first = await VersionAsync(api, studio);
        var second = await VersionAsync(api, studio, editor);
        using var restricted = await api.SendAsync(HttpMethod.Put, studio, Owner, JsonContent.Create(new
            { title = "Invited guests", description = "Invite only", audience = "People", stateToken = first }));
        Assert.Equal(HttpStatusCode.OK, restricted.StatusCode);
        var current = (await restricted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("stateToken").GetString();
        Assert.NotEqual(second, current);
        Assert.Equal(current, await VersionAsync(api, studio, editor));

        Task<HttpResponseMessage> Save(string? stateToken) =>
            api.SendAsync(HttpMethod.Put, studio, editor, JsonContent.Create(new
                { title = "Renamed", description = "A test game", audience = "Team", stateToken }));
        foreach (var token in new[] { second, null })
        {
            using var stale = await Save(token);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var problem = await stale.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("work-conflict", problem.GetProperty("code").GetString());
        }
        var work = await api.WorkAsync(id);
        Assert.Equal(("Invited guests", WorkAudience.People, true), (work.Title, work.Audience, work.IsPublished));

        // A token is never permission. A former member must not learn whether the version matches.
        api.Accounts.Leave(api.WorkspaceId, editor);
        using var denied = await Save(current);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using var hidden = await Save(second);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(WorkAudience.People, (await api.WorkAsync(id)).Audience);
    }

    [PostgresFact]
    public async Task A_direct_edit_updates_the_live_page_and_catalog_in_one_revision()
    {
        await using var api = await StartAsync();
        var workId = await api.CreateWorkAsync(WorkAudience.Public, published: true);
        var studio = $"/api/workspaces/{api.WorkspaceId}/works/{workId}";

        using (var edit = await api.SendAsync(HttpMethod.Put, studio, Owner, JsonContent.Create(new
               {
                   stateToken = await VersionAsync(api, studio),
                   title = "Moonlit Run", description = "Run under the moons.", audience = "Public",
                   labels = new { genre = "platformer" }, controls = "  Arrow keys move.\nSpace jumps. ",
                   inputDevices = new[] { "touch", "keyboard" }, mobileFriendly = true, displayMode = "standard",
                   supportUrl = "https://ko-fi.com/moonlit", color = "#FFB224"
               })))
        {
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
            var view = await edit.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal((2, 2), (view.GetProperty("metadataRevision").GetInt32(),
                view.GetProperty("liveMetadataRevision").GetInt32()));
            Assert.Equal(("Arrow keys move.\nSpace jumps.", "standard"),
                (view.GetProperty("controls").GetString(), view.GetProperty("displayMode").GetString()));
        }

        var live = await DetailsAsync(api, workId, null);
        Assert.Equal(("https://ko-fi.com/moonlit", "#ffb224"),
            (live.GetProperty("supportUrl").GetString(), live.GetProperty("color").GetString()));
        Assert.Equal(("Moonlit Run", "Run under the moons.", "standard", true), (live.GetProperty("title").GetString(),
            live.GetProperty("description").GetString(), live.GetProperty("displayMode").GetString(),
            live.GetProperty("mobileFriendly").GetBoolean()));
        var maker = api.WorkspaceId.Replace('_', '-');
        Assert.Equal((maker, "Arrow keys move.\nSpace jumps."), (live.GetProperty("maker").GetProperty("handle").GetString(),
            live.GetProperty("controls").GetString()));
        Assert.Equal("""{"genre":"platformer"}""", live.GetProperty("labels").GetRawText());
        Assert.Equal(["Moonlit Run"], await CatalogTitlesAsync(api, "?q=Moonlit"));
        Assert.Equal(["Moonlit Run"], await CatalogTitlesAsync(api, "?label=genre:platformer"));
        Assert.Equal(2, (await api.WorkAsync(workId)).LiveMetadataRevision);

        var preview = await DetailsAsync(api, workId, Owner, preview: true);
        Assert.Equal(("Moonlit Run", maker, "Arrow keys move.\nSpace jumps."),
            (preview.GetProperty("title").GetString(), preview.GetProperty("maker").GetProperty("handle").GetString(),
                preview.GetProperty("controls").GetString()));
        Assert.Equal(["keyboard", "touch"],
            preview.GetProperty("inputDevices").EnumerateArray().Select(d => d.GetString()));
    }

    [PostgresFact]
    public async Task A_work_leaving_and_rejoining_the_public_shows_its_details_to_whoever_may_play_it()
    {
        await using var api = await StartAsync();
        var workId = await api.CreateWorkAsync(WorkAudience.Public, published: true);
        var studio = $"/api/workspaces/{api.WorkspaceId}/works/{workId}";
        async Task<HttpResponseMessage> Edit(string title, string audience) =>
            await api.SendAsync(HttpMethod.Put, studio, Owner, JsonContent.Create(new
                { title, description = "A test game", audience, stateToken = await VersionAsync(api, studio) }));

        // A team work shows its members every change at once, and stays published.
        using (var team = await Edit("Team title", "Team"))
            Assert.Equal(HttpStatusCode.OK, team.StatusCode);
        Assert.Equal("Team title", (await DetailsAsync(api, workId, Viewer)).GetProperty("title").GetString());
        Assert.True((await api.WorkAsync(workId)).IsPublished);

        // Opening it to everyone keeps it live too, and is its first time in the catalog.
        using (var again = await Edit("Public title", "Public"))
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var work = await api.WorkAsync(workId);
        Assert.Equal((true, 3, 3), (work.IsPublished, work.MetadataRevision, work.LiveMetadataRevision));
        Assert.Equal("Public title", (await DetailsAsync(api, workId, null)).GetProperty("title").GetString());
        var first = work.FirstPublishedAt;
        Assert.NotNull(first);

        using (var unpublish = await api.SendAsync(HttpMethod.Put, $"{studio}/publication", Owner,
                   JsonContent.Create(new { published = false })))
            Assert.Equal(HttpStatusCode.OK, unpublish.StatusCode);
        using (var hidden = await api.GetAsync($"/api/works/{workId}", null))
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using (var stale = await api.SendAsync(HttpMethod.Put, $"{studio}/publication", Owner,
                   JsonContent.Create(new { published = true })))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var intended = work.ActiveReleaseId;
        work.ActiveReleaseId = Guid.NewGuid();
        using (var stale = await api.SendAsync(HttpMethod.Put, $"{studio}/publication", Owner,
                   JsonContent.Create(PublicationBody.For(work))))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        work.ActiveReleaseId = intended;
        Assert.False((await api.WorkAsync(workId)).IsPublished);
        using (var publish = await api.SendAsync(HttpMethod.Put, $"{studio}/publication", Owner,
                   JsonContent.Create(PublicationBody.For(work))))
            Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        // Publishing it again doesn't move when it was first listed.
        Assert.Equal(first, (await api.WorkAsync(workId)).FirstPublishedAt);
    }

    [PostgresFact]
    public async Task A_public_works_achievement_edits_are_immediately_playable()
    {
        await using var api = await StartAsync();
        var workId = await api.CreateWorkAsync(WorkAudience.Public, published: true);
        var studio = $"/api/workspaces/{api.WorkspaceId}/works/{workId}";
        await api.DbAsync(db => db.Works.Where(g => g.Id == workId).ExecuteUpdateAsync(set => set
            .SetProperty(g => g.AchievementsJson, """[{"id":"first_win","name":"First win","hidden":false}]""")
            .SetProperty(g => g.LiveAchievementsJson, """[{"id":"first_win","name":"First win","hidden":false}]""")));

        using (var edit = await api.SendAsync(HttpMethod.Put, $"{studio}/achievements", Owner, JsonContent.Create(new
               {
                   achievements = new object[]
                   {
                       new { id = "first_win", name = "First win" }, new { id = "cellar", name = "The cellar", hidden = true }
                   }
               })))
        {
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
            var view = await edit.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(2, view.GetProperty("achievements").GetArrayLength());
            Assert.False(view.TryGetProperty("pendingReview", out _));
        }
        var work = await api.WorkAsync(workId);
        Assert.Equal((true, 2, 2), (work.IsPublished, work.MetadataRevision, work.LiveMetadataRevision));
        Assert.Equal(2, (await ServiceAsync(api, workId, Owner, "listAchievements", new { }, preview: true))
            .GetProperty("total").GetInt32());

        var page = await PageAsync(api, workId);
        Assert.Equal((2, 1), (page.GetProperty("total").GetInt32(), page.GetProperty("hiddenLocked").GetInt32()));
        Assert.True((await ServiceAsync(api, workId, Guest, "unlockAchievement", new { achievement = "cellar" }))
            .GetProperty("newlyUnlocked").GetBoolean());
        using var after = await api.GetAsync($"{studio}/achievements", Owner);
        var achievements = (await after.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("achievements");
        Assert.Equal(1, achievements[1].GetProperty("players").GetInt32());
    }

    private static async Task<JsonElement> PageAsync(WorkMediaApi api, Guid workId)
    {
        using var response = await api.GetAsync($"/api/works/{workId}/achievements", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> ServiceAsync(WorkMediaApi api, Guid workId, string subject, string method,
        object payload, bool preview = false)
    {
        using var response = await api.SendAsync(HttpMethod.Post,
            $"/api/works/{workId}/services{(preview ? "?preview=true" : "")}", subject,
            JsonContent.Create(new { method, payload }));
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> DetailsAsync(WorkMediaApi api, Guid workId, string? subject,
        bool preview = false)
    {
        using var response = await api.GetAsync($"/api/works/{workId}" + (preview ? "?preview=true" : ""), subject);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<List<string?>> CatalogTitlesAsync(WorkMediaApi api, string query)
    {
        using var response = await api.GetAsync("/api/works" + query, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ListPage<JsonElement>>())!.Items
            .Select(card => card.GetProperty("title").GetString()).ToList();
    }
}
