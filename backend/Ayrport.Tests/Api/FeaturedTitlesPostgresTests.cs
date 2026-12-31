using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>The titles that an operator chooses for the first page.</summary>
public sealed class FeaturedTitlesPostgresTests
{
    private const string Operator = "operator";

    [PostgresFact]
    public async Task Only_an_operator_chooses_and_the_lists_show_what_the_catalog_does()
    {
        await using var people = await StartAsync();
        using var chooser = people.As(Operator);
        using var editor = people.As("editor");
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("works", "editor");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Evening");
        var story = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Harbour",
            change: TestVersions.Kind("read", "story"));
        await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Not chosen");
        await PlayableWorks.PictureAsync(db, work);
        await PlayableWorks.PictureAsync(db, story);

        Assert.False(await FeaturedAsync(chooser, $"/api/works/{work}"));
        foreach (var other in new[] { editor, guest })
        {
            Assert.Null(await FeaturedAsync(other, $"/api/works/{work}"));
            var refused = (await other.PutAsync($"/api/works/{work}/featured", null)).StatusCode;
            Assert.Equal(other == editor ? HttpStatusCode.NotFound : HttpStatusCode.Unauthorized, refused);
        }
        foreach (var id in new[] { work, story })
            Assert.Equal(HttpStatusCode.NoContent, (await chooser.PutAsync($"/api/works/{id}/featured", null)).StatusCode);
        Assert.True(await FeaturedAsync(chooser, $"/api/works/{work}"));
        Assert.True(await FeaturedAsync(chooser, $"/api/works/{story}"));
        Assert.Equal([work], await ListAsync(guest, "game"));
        Assert.Equal([story], await ListAsync(guest, "story"));

        // A hidden title is in no list, and comes back chosen.
        await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Empty(await ListAsync(guest, "game"));
        Assert.Equal([story], await ListAsync(guest, "story"));
        await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, (DateTimeOffset?)null));
        Assert.Equal([work], await ListAsync(guest, "game"));

        Assert.Equal(HttpStatusCode.NoContent, (await chooser.DeleteAsync($"/api/works/{work}/featured")).StatusCode);
        Assert.Empty(await ListAsync(guest, "game"));
    }

    [PostgresFact]
    public async Task A_title_needs_a_picture_and_everyone_as_its_audience()
    {
        await using var people = await StartAsync();
        using var chooser = people.As(Operator);
        var workspace = people.Accounts.Team("works", "editor", (Operator, WorkspaceRole.Member));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var bare = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
        var team = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Team);
        var unlisted = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Unlisted);
        var mature = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public,
            rating: new(ContentRating.ForAdults, ["Family bereavement"]));
        foreach (var id in new[] { team, unlisted, mature }) await PlayableWorks.PictureAsync(db, id);

        foreach (var id in new[] { bare, team, unlisted, mature })
        {
            using var refused = await chooser.PutAsync($"/api/works/{id}/featured", null);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("not-featurable", problem.GetProperty("code").GetString());
        }
        Assert.Equal(HttpStatusCode.NotFound,
            (await chooser.PutAsync($"/api/works/{Guid.NewGuid()}/featured", null)).StatusCode);
        Assert.False(await db.Works.AnyAsync(g => g.IsFeatured));
    }

    private static async Task<bool?> FeaturedAsync(HttpClient client, string path) =>
        (await client.GetFromJsonAsync<WorkView>(path))!.Featured;

    private static async Task<IEnumerable<Guid>> ListAsync(HttpClient client, string category) =>
        (await client.GetFromJsonAsync<ListPage<WorkView>>($"/api/works?featured=true&category={category}"))!.Items.Select(card => card.Id);

    private static Task<TeamPeople> StartAsync() =>
        TeamPeople.CreateAsync((connection, subject, claims) => new AyrportApiFactory(new()
        {
            ["ConnectionStrings:Database"] = connection,
            ["Operator:Subjects:0"] = Operator
        }, configure: builder => builder.UseTestSubject(subject, claims)));
}
