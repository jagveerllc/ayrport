using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Api.Delivery;
using Ayrport.Api.Remixes;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Ayrport.Tests.Publishing.RemixGrantPostgresTests;

namespace Ayrport.Tests.Publishing;

public sealed class RemixCopyPostgresTests
{
    private const string Editor = "copy-editor";

    [PostgresFact]
    public async Task One_private_copy_per_accepted_release_preserves_only_the_reviewed_subset()
    {
        await using var api = await WorkMediaApi.StartAsync();
        var workspace = api.Accounts.Team("studio", Editor);
        api.Accounts.Publish(workspace);
        await using var server = Server(api);
        await using var original = server.WithWebHostBuilder(b => b.UseTestSubject(WorkMediaApi.Owner));
        await using var other = server.WithWebHostBuilder(b => b.UseTestSubject(Editor));
        using var owner = original.CreateClient();
        using var recipient = other.CreateClient();
        var path = $"/api/workspaces/{workspace}/remixes";
        var source = await SeedAsync(api);
        var offer = await GrantAsync(owner, api, source);
        var accept = new
        {
            offer.GrantId, offer.Digest, offer.TermsVersion, requestId = Guid.NewGuid(),
            accepted = true, title = "Independent", slug = "copy"
        };
        Assert.Equal(HttpStatusCode.BadRequest,
            (await recipient.PostAsJsonAsync(path, accept with { accepted = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await recipient.PostAsJsonAsync(path, accept with { Digest = new string('0', 64) })).StatusCode);
        var pending = await Task.WhenAll(recipient.PostAsJsonAsync(path, accept), recipient.PostAsJsonAsync(path, accept));
        foreach (var response in pending) response.EnsureSuccessStatusCode();
        var made = await pending[0].Content.ReadFromJsonAsync<NewWork>(WorkMediaApi.Json);
        var copy = (await pending[1].Content.ReadFromJsonAsync<NewWork>(WorkMediaApi.Json))!;
        Assert.Equal(copy.Id, made!.Id);
        Assert.NotEqual(source, copy.Id);
        Assert.Equal(WorkAudience.Private, copy.Audience);
        Assert.False(copy.IsPublished || copy.Paid || copy.HasVersion);
        Assert.Equal(workspace, copy.WorkspaceId);
        await api.DbAsync(async db =>
        {
            var link = await db.RemixCopies.SingleAsync(c => c.RequestId == accept.requestId);
            Assert.Equal(copy.Id, link.WorkId);
            Assert.Equal(source, link.SourceWorkId);
            Assert.Equal(offer.Credit, link.Credit);
            Assert.Equal(offer.Terms, link.Terms);
            Assert.Equal(offer.Components, link.Components);
            var draft = await db.WorkDrafts.SingleAsync(d => d.WorkId == copy.Id);
            Assert.Null(draft.ReleaseId);
            Assert.DoesNotContain(api.WorkspaceId, draft.Content);
            Assert.DoesNotContain(source.ToString(), draft.Content);
            var original = (await db.WorkReleases.SingleAsync(r => r.WorkId == source)).Contents!.Id;
            await CreditsAsync(JsonSerializer.Deserialize<JsonElement>(draft.Content), copy.Id, original);
            Assert.False(await db.WorkReleases.AnyAsync(r => r.WorkId == copy.Id));
        });
        Assert.Equal(HttpStatusCode.Conflict,
            (await recipient.PostAsJsonAsync(path, accept with { title = "A different title" })).StatusCode);
        // Retirement prevents a fresh acceptance without confiscating or duplicating an earlier one.
        await api.DbAsync(db => new WorkRetirement(db).RetireAsync(source, DateTimeOffset.UtcNow));
        var replay = await recipient.PostAsJsonAsync(path, accept);
        replay.EnsureSuccessStatusCode();
        Assert.Equal(copy.Id, (await replay.Content.ReadFromJsonAsync<NewWork>(WorkMediaApi.Json))!.Id);
        Assert.Equal(HttpStatusCode.NotFound,
            (await recipient.PostAsJsonAsync(path, accept with { requestId = Guid.NewGuid() })).StatusCode);
    }

    /// <summary>
    /// The copy is another work: it names the original and has none of its rights, and a version of it has an id of its own.
    /// </summary>
    private static async Task CreditsAsync(JsonElement project, Guid copy, Guid original)
    {
        Assert.True(WorkProject.Ready(project));
        var texts = project.GetProperty("files").EnumerateArray()
            .ToDictionary(file => file.GetProperty("path").GetString()!, file => file.GetProperty("text").GetString()!);
        Assert.Equal(["ayr.json", "index.html", "notes.txt"], texts.Keys.Order());
        var list = JsonNode.Parse(texts["ayr.json"])!.AsObject();
        foreach (var name in new[] { "id", "license", "copyright", "homepage", "date", "changes", "cover" })
            Assert.False(list.ContainsKey(name), name);
        Assert.Equal(("1.0.0", "Independent", River.Description, """[{"name":"@studio"}]"""),
            ((string?)list["version"], (string?)list["title"], (string?)list["description"], list["creators"]!.ToJsonString()));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse($$"""
            [
              { "title": "River", "creators": [{ "name": "Mara Example" }], "id": "{{original}}", "license": { "spdx": "CC-BY-4.0" },
                "homepage": "https://river.example/" },
              { "title": "Rain", "creators": [{ "name": "Jo Example" }] }
            ]
            """), list["basedOn"]), list["basedOn"]!.ToJsonString());
        Assert.Equal("""[{"path":"notes.txt","description":"What was left out","type":"text/plain"},{"path":"index.html","type":"text/html"}]""",
            list["files"]!.ToJsonString());
        var version = await ArtifactTestFiles.ReadAsync(project, copy, _ => throw new InvalidOperationException("It has text files only."));
        Assert.Equal(copy, version.Contents.Id);
    }

    [Fact]
    public void A_copy_names_at_most_50_origins_the_newest_first()
    {
        var origins = string.Join(',', Enumerable.Range(1, 50).Select(i => $$"""{ "title": "Work {{i}}", "creators": [{ "name": "Jo" }] }"""));
        var contents = JsonNode.Parse(TestVersions.Json(River))!;
        contents["basedOn"] = JsonNode.Parse($"[{origins}]");
        contents["files"] = new JsonArray(new JsonObject { ["path"] = "index.html" });
        var copy = JsonNode.Parse(RemixManifest.Copy(JsonSerializer.SerializeToElement(contents),
            new Dictionary<string, string> { ["index.html"] = "Rain" }, "Delta", "@studio"))!;
        var titles = JsonNode.Parse((string)copy["files"]![0]!["text"]!)!["basedOn"]!.AsArray().Select(one => (string?)one!["title"]).ToList();
        Assert.Equal((50, "River", "Work 1", "Work 49"), (titles.Count, titles[0], titles[1], titles[^1]));
    }

    [PostgresFact]
    public async Task Account_erasure_cannot_scrub_an_offer_during_the_destination_recheck()
    {
        await using var api = await WorkMediaApi.StartAsync();
        await using var server = Server(api);
        await using var host = server.WithWebHostBuilder(b => b.UseTestSubject(WorkMediaApi.Owner));
        using var owner = host.CreateClient();
        var offer = await GrantAsync(owner, api, await SeedAsync(api));
        var grant = offer.GrantId!.Value;
        var deletion = new PlayerDataScope(WorkMediaApi.Owner, null, AccountDeleted: true);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var sources = scope.ServiceProvider.GetRequiredService<RemixSources>();
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            // Pause after the eligibility check, at the point when rechecking the destination can yield.
            Assert.NotNull(await sources.ReadAsync(grant, default));
            await api.DbAsync(async eraser =>
            {
                await eraser.Database.OpenConnectionAsync();
                await eraser.Database.ExecuteSqlRawAsync("SET lock_timeout = '200ms'");
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    new PlayerDataEraser(eraser).EraseAsync(deletion));
                Assert.Equal(PostgresErrorCodes.LockNotAvailable, Assert.IsType<PostgresException>(error.InnerException).SqlState);
            });
            await transaction.CommitAsync();
        }
        await api.DbAsync(eraser => new PlayerDataEraser(eraser).EraseAsync(deletion));
        await using var again = await db.Database.BeginTransactionAsync();
        Assert.Null(await sources.ReadAsync(grant, default));
    }

    [PostgresFact]
    public async Task Withdrawal_serializes_against_a_copy_and_only_stops_later_creations()
    {
        await using var api = await WorkMediaApi.StartAsync();
        var workspace = api.Accounts.Team("receiver", Editor);
        api.Accounts.Publish(workspace);
        await using var server = Server(api);
        await using var original = server.WithWebHostBuilder(b => b.UseTestSubject(WorkMediaApi.Owner));
        await using var other = server.WithWebHostBuilder(b => b.UseTestSubject(Editor));
        using var owner = original.CreateClient();
        using var editor = other.CreateClient();
        var source = await SeedAsync(api);
        var offer = await GrantAsync(owner, api, source);
        var request = new { offer.GrantId, offer.Digest, offer.TermsVersion, title = "Race", accepted = true, requestId = Guid.NewGuid() };
        var target = $"/api/workspaces/{workspace}/remixes";
        var race = await Task.WhenAll(
            editor.PostAsJsonAsync(target, request),
            owner.DeleteAsync($"/api/workspaces/{api.WorkspaceId}/works/{source}/remix?grantId={offer.GrantId}"));
        race[1].EnsureSuccessStatusCode();
        Assert.True(race[0].StatusCode is HttpStatusCode.Created or HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.NotFound, (await editor.PostAsJsonAsync(target, request with { requestId = Guid.NewGuid() })).StatusCode);
        var expected = race[0].StatusCode == HttpStatusCode.Created ? 1 : 0;
        await api.DbAsync(async db =>
        {
            Assert.Equal(expected, await db.Works.CountAsync(g => g.WorkspaceId == workspace));
            Assert.Equal(expected, await db.RemixCopies.CountAsync(c => c.WorkspaceId == workspace));
            Assert.Equal(expected, await db.WorkDrafts.CountAsync(d => db.Works.Any(g => g.WorkspaceId == workspace && g.Id == d.WorkId)));
        });
    }

    [PostgresFact]
    public async Task The_destination_must_have_room_and_a_current_editor_even_on_retry()
    {
        await using var api = await WorkMediaApi.StartAsync();
        var workspace = api.Accounts.Team("quota", WorkMediaApi.Owner, (Editor, WorkspaceRole.Admin));
        api.Accounts.Publish(workspace, limits: new() { ["games"] = 1 });
        await using var server = Server(api);
        await using var original = server.WithWebHostBuilder(b => b.UseTestSubject(WorkMediaApi.Owner));
        await using var other = server.WithWebHostBuilder(b => b.UseTestSubject(Editor));
        using var owner = original.CreateClient();
        using var editor = other.CreateClient();
        var source = await SeedAsync(api);
        var offer = await GrantAsync(owner, api, source);
        var input = new { offer.GrantId, offer.Digest, offer.TermsVersion, title = "Copy", accepted = true, requestId = Guid.NewGuid() };
        var url = $"/api/workspaces/{workspace}/remixes";
        (await editor.PostAsJsonAsync(url, input)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.PaymentRequired, (await editor.PostAsJsonAsync(url, input with { requestId = Guid.NewGuid() })).StatusCode);
        api.Accounts.Leave(workspace, Editor);
        Assert.False((await editor.PostAsJsonAsync(url, input)).IsSuccessStatusCode);
        Assert.Equal(1, await api.DbAsync(db => db.RemixCopies.CountAsync()));
    }
}
