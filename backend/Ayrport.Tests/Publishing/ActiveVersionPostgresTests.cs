using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using static Ayrport.Tests.Media.WorkMediaApi;

namespace Ayrport.Tests.Publishing;

/// <summary>What people see of a title: what its active version says, for whom its makers chose.</summary>
public sealed class ActiveVersionPostgresTests
{
    private static string Studio(WorkMediaApi api, Guid work) => $"/api/workspaces/{api.WorkspaceId}/works/{work}";

    private static async Task<JsonElement> Ok(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    private static async Task Refused(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        using (response)
            Assert.Equal((status, code), (response.StatusCode,
                (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()));
    }

    private static async Task<string> TokenAsync(WorkMediaApi api, Guid work, string subject = Owner) =>
        (await Ok(await api.GetAsync(Studio(api, work), subject))).GetProperty("stateToken").GetString()!;

    private static Task<HttpResponseMessage> Change(WorkMediaApi api, Guid work, WorkAudience audience, string? stateToken,
        string subject = Owner) =>
        api.SendAsync(HttpMethod.Put, Studio(api, work), subject, JsonContent.Create(new { audience = audience.ToString(), stateToken }));

    private static Task<HttpResponseMessage> Publish(WorkMediaApi api, Guid work, object body) =>
        api.SendAsync(HttpMethod.Put, Studio(api, work) + "/publication", Owner, JsonContent.Create(body));

    private static Task<HttpResponseMessage> Activate(WorkMediaApi api, Guid work, Guid releaseId) =>
        api.SendAsync(HttpMethod.Put, Studio(api, work) + "/active-release", Owner, JsonContent.Create(new { releaseId }));

    private static Task<Guid> AddAsync(WorkMediaApi api, Guid work, WorkContents says, string cover) => api.DbAsync(async db =>
    {
        var release = TestVersions.Release(work, says);
        release.CoverSha256 = new string(cover[0], 64);
        db.WorkReleases.Add(release);
        db.ReleaseFiles.Add(TestVersions.File(release.Id));
        await db.SaveChangesAsync();
        return release.Id;
    });

    [PostgresFact]
    public async Task The_page_and_the_catalog_say_what_the_active_version_says()
    {
        await using var api = await StartAsync();
        var work = await api.CreateWorkAsync(WorkAudience.Public, published: true);
        var before = (await api.WorkAsync(work)).ActiveReleaseId!.Value;
        var picture = await api.DbAsync(db => PlayableWorks.PictureAsync(db, work));
        async Task<JsonElement> Page() => await Ok(await api.GetAsync($"/api/works/{work}", null));
        async Task<string[]> Found(string query) => [.. (await (await api.GetAsync("/api/works" + query, null)).Content
            .ReadFromJsonAsync<ListPage<JsonElement>>())!.Items.Select(card => card.GetProperty("title").GetString()!)];
        Assert.Contains(picture.ToString(), (await Page()).GetProperty("media").GetRawText());

        var says = TestVersions.Says("Moonlit Pages", "2.0.0") with
        {
            Description = "Read under the moons.", Cover = new("art/moons.png", "Two moons"), Color = "#ffb224", Action = "read",
            Categories = ["story"], Content = new("teens", ["mild-violence"])
        };
        var next = await AddAsync(api, work, says, cover: "c");
        // It changes nothing until it is the active one.
        Assert.Equal(("Media game", "play"), ((await Page()).GetProperty("title").GetString(),
            (await Page()).GetProperty("action").GetString()));
        Assert.Empty(await Found("?q=Moonlit"));
        await Ok(await Activate(api, work, next));

        var page = await Page();
        Assert.Equal(("Moonlit Pages", "Read under the moons.", "read", "#ffb224"), (page.GetProperty("title").GetString(),
            page.GetProperty("description").GetString(), page.GetProperty("action").GetString(), page.GetProperty("color").GetString()));
        Assert.Equal(("""["story"]""", """{"audience":"teens","notes":["mild-violence"]}"""),
            (page.GetProperty("categories").GetRawText(), page.GetProperty("content").GetRawText()));
        var file = page.GetProperty("file");
        Assert.Equal(("2.0.0", "Two moons"), (file.GetProperty("version").GetString(),
            file.GetProperty("cover").GetProperty("alt").GetString()));
        // The other version's cover isn't this one's.
        Assert.DoesNotContain(picture.ToString(), page.GetProperty("media").GetRawText());
        Assert.Equal(["Moonlit Pages"], await Found("?q=Moonlit"));
        Assert.Equal(["Moonlit Pages"], await Found("?category=story"));
        Assert.Empty(await Found("?category=game"));

        await Ok(await Activate(api, work, before));
        page = await Page();
        Assert.Equal(("Media game", "1.0.0"), (page.GetProperty("title").GetString(),
            page.GetProperty("file").GetProperty("version").GetString()));
        Assert.Contains(picture.ToString(), page.GetProperty("media").GetRawText());
    }

    [PostgresFact]
    public async Task Previews_go_live_with_their_version_and_one_with_the_same_name_stays_the_same()
    {
        await using var api = await StartAsync();
        var work = await api.CreateWorkAsync(WorkAudience.Public, published: true);
        var first = TestVersions.Says(version: "1.1.0") with { Previews = [TestVersions.Challenge(),
            TestVersions.Challenge("lake", "The lake")] };
        var one = await AddAsync(api, work, first, cover: "c");
        var two = await AddAsync(api, work, first with
        {
            Version = "1.2.0", Previews = [TestVersions.Challenge(title: "Six", seconds: 20), TestVersions.Excerpt()]
        }, cover: "c");
        async Task<Dictionary<string, JsonElement>> Shown() => (await Ok(await api.GetAsync($"/api/works/{work}/previews", null)))
            .EnumerateArray().ToDictionary(card => card.GetProperty("preview").GetString()!);
        Assert.Empty(await Shown());

        await Ok(await Activate(api, work, one));
        var cards = await Shown();
        Assert.Equal(["five", "lake"], cards.Keys.Order());
        var five = cards["five"].GetProperty("previewId").GetGuid();
        await Ok(await api.SendAsync(HttpMethod.Put, Studio(api, work) + "/previews/lake", Owner,
            JsonContent.Create(new { shown = false })));
        Assert.Equal(["five"], (await Shown()).Keys);

        // Who won it and who saw it go by this ID, so a new version of a preview keeps it.
        await Ok(await Activate(api, work, two));
        cards = await Shown();
        Assert.Equal(["five", "sample"], cards.Keys.Order());
        Assert.Equal((five, "Six", 20), (cards["five"].GetProperty("previewId").GetGuid(), cards["five"].GetProperty("title").GetString(),
            cards["five"].GetProperty("seconds").GetInt32()));

        // Its maker turned it off. That a version brings it back doesn't turn it on.
        await Ok(await Activate(api, work, one));
        Assert.Equal(["five"], (await Shown()).Keys);
        var studio = await Ok(await api.GetAsync(Studio(api, work) + "/previews", Owner));
        Assert.Equal([("five", true), ("lake", false)], studio.EnumerateArray()
            .Select(p => (p.GetProperty("preview").GetString()!, p.GetProperty("shown").GetBoolean())).Order());
        await Ok(await api.SendAsync(HttpMethod.Put, Studio(api, work) + "/previews/lake", Owner,
            JsonContent.Create(new { shown = true })));
        Assert.Equal(["five", "lake"], (await Shown()).Keys.Order());
    }

    [PostgresFact]
    public async Task A_stale_change_cannot_restore_team_access()
    {
        await using var api = await StartAsync();
        var id = await api.CreateWorkAsync(WorkAudience.Team, published: true);
        const string editor = "second-publisher";
        api.Accounts.Join(api.WorkspaceId, editor, WorkspaceRole.Member);

        var second = await TokenAsync(api, id, editor);
        var current = (await Ok(await Change(api, id, WorkAudience.People, await TokenAsync(api, id)))).GetProperty("stateToken")
            .GetString();
        Assert.NotEqual(second, current);
        Assert.Equal(current, await TokenAsync(api, id, editor));
        foreach (var token in new[] { second, null })
            await Refused(await Change(api, id, WorkAudience.Team, token, editor), HttpStatusCode.Conflict, "work-conflict");
        var work = await api.WorkAsync(id);
        Assert.Equal((WorkAudience.People, true), (work.Audience, work.IsPublished));

        // A token is never permission. A former member must not learn whether the version matches.
        api.Accounts.Leave(api.WorkspaceId, editor);
        foreach (var token in new[] { current, second })
            await Refused(await Change(api, id, WorkAudience.Team, token, editor), HttpStatusCode.NotFound, "not-found");
        Assert.Equal(WorkAudience.People, (await api.WorkAsync(id)).Audience);
    }

    [PostgresFact]
    public async Task A_title_that_leaves_and_rejoins_the_public_is_open_to_whoever_may_play_it()
    {
        await using var api = await StartAsync();
        var id = await api.CreateWorkAsync(WorkAudience.Team, published: true);
        await api.DbAsync(db => db.Works.Where(w => w.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(w => w.FirstPublishedAt, (DateTimeOffset?)null)));
        await Ok(await api.GetAsync($"/api/works/{id}", Viewer));
        await Refused(await api.GetAsync($"/api/works/{id}", null), HttpStatusCode.NotFound, "not-found");

        // Opening it to everyone keeps it live, and is its first time in the catalog.
        await Ok(await Change(api, id, WorkAudience.Public, await TokenAsync(api, id)));
        var work = await api.WorkAsync(id);
        var first = Assert.NotNull(work.FirstPublishedAt);
        Assert.True(work.IsPublished);
        await Ok(await api.GetAsync($"/api/works/{id}", null));

        await Ok(await Publish(api, id, new { published = false }));
        await Refused(await api.GetAsync($"/api/works/{id}", null), HttpStatusCode.NotFound, "title-offline");
        // Neither without what the publisher saw nor with what it was before it went offline.
        foreach (var body in new object[] { new { published = true }, PublicationBody.For(work) })
            await Refused(await Publish(api, id, body), HttpStatusCode.Conflict, "work-conflict");
        Assert.False((await api.WorkAsync(id)).IsPublished);
        await Ok(await Publish(api, id, new { published = true, stateToken = await TokenAsync(api, id) }));
        // Publishing it again doesn't move when it was first listed.
        Assert.Equal(first, (await api.WorkAsync(id)).FirstPublishedAt);
    }

    [PostgresFact]
    public async Task What_does_not_say_who_it_is_for_never_becomes_public()
    {
        await using var api = await StartAsync();
        var id = await api.CreateWorkAsync(WorkAudience.Public, published: true);
        var before = (await api.WorkAsync(id)).ActiveReleaseId!.Value;
        var silent = await AddAsync(api, id, TestVersions.Says(version: "2.0.0") with { Content = ContentRating.Unknown }, cover: "c");
        async Task Unknown(HttpResponseMessage response) => await Refused(response, HttpStatusCode.Conflict, "audience-unknown");

        await Unknown(await Activate(api, id, silent));
        Assert.Equal((before, true), ((await api.WorkAsync(id)).ActiveReleaseId!.Value, (await api.WorkAsync(id)).IsPublished));
        foreach (var audience in new[] { WorkAudience.Unlisted, WorkAudience.Team, WorkAudience.People })
        {
            await Ok(await Change(api, id, audience, await TokenAsync(api, id)));
            await Ok(await Activate(api, id, silent));
            await Unknown(await Change(api, id, WorkAudience.Public, await TokenAsync(api, id)));
            Assert.Equal((audience, true), ((await api.WorkAsync(id)).Audience, (await api.WorkAsync(id)).IsPublished));
        }
        // Offline it can be set to everyone. It can't go live then.
        await Ok(await Publish(api, id, new { published = false }));
        await Ok(await Change(api, id, WorkAudience.Public, await TokenAsync(api, id)));
        await Unknown(await Publish(api, id, new { published = true, stateToken = await TokenAsync(api, id) }));
        await Ok(await Activate(api, id, before));
        await Ok(await Publish(api, id, new { published = true, stateToken = await TokenAsync(api, id) }));
    }
}
