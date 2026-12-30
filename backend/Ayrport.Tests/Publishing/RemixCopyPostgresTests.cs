using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using static Ayrport.Tests.Publishing.RemixGrantPostgresTests;

namespace Ayrport.Tests.Publishing;

public sealed class RemixCopyPostgresTests
{
    private const string Editor = "copy-editor";

    [PostgresFact]
    public async Task One_private_copy_per_accepted_release_preserves_only_the_reviewed_subset()
    {
        await using var api = await GameMediaApi.StartAsync();
        var workspace = api.Accounts.Team("studio", Editor);
        api.Accounts.Publish(workspace);
        await using var server = Server(api);
        await using var original = server.WithWebHostBuilder(b => b.UseTestSubject(GameMediaApi.Owner));
        await using var other = server.WithWebHostBuilder(b => b.UseTestSubject(Editor));
        using var owner = original.CreateClient();
        using var recipient = other.CreateClient();
        var path = $"/api/workspaces/{workspace}/remixes";
        foreach (var kit in new[] { "poem", "lantern-v1", "ember-v1" })
        {
            var source = await SeedAsync(api, kit);
            var offer = await GrantAsync(owner, api, source);
            var accept = new
            {
                offer.GrantId, offer.Digest, offer.TermsVersion, requestId = Guid.NewGuid(),
                accepted = true, title = "Independent " + kit, slug = "copy-" + kit
            };
            Assert.Equal(HttpStatusCode.BadRequest,
                (await recipient.PostAsJsonAsync(path, accept with { accepted = false })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await recipient.PostAsJsonAsync(path, accept with { Digest = new string('0', 64) })).StatusCode);
            var pending = await Task.WhenAll(recipient.PostAsJsonAsync(path, accept), recipient.PostAsJsonAsync(path, accept));
            foreach (var response in pending) response.EnsureSuccessStatusCode();
            var made = await pending[0].Content.ReadFromJsonAsync<GameDraft>();
            var copy = (await pending[1].Content.ReadFromJsonAsync<GameDraft>())!;
            Assert.Equal(copy.Id, made!.Id);
            Assert.NotEqual(source, copy.Id);
            Assert.Equal(GameAudience.Private, copy.Audience);
            Assert.False(copy.IsPublished || copy.Paid || copy.HasValidatedRelease);
            Assert.Equal(workspace, copy.WorkspaceId);
            Assert.Equal(offer.Kind, copy.Kind);
            await api.DbAsync(async db =>
            {
                var link = await db.RemixCopies.SingleAsync(c => c.RequestId == accept.requestId);
                Assert.Equal(copy.Id, link.GameId);
                Assert.Equal(source, link.SourceGameId);
                Assert.Equal(offer.Credit, link.Credit);
                Assert.Equal(offer.Terms, link.Terms);
                Assert.Equal(offer.Components, link.Components);
                var draft = await db.WorkDrafts.SingleAsync(d => d.GameId == copy.Id);
                Assert.Null(draft.ReleaseId);
                Assert.DoesNotContain(api.WorkspaceId, draft.Content);
                Assert.DoesNotContain(source.ToString(), draft.Content);
                var document = JsonSerializer.Deserialize<JsonElement>(draft.Content);
                if (kit == "poem") Assert.True(StarterContent.Valid(copy.Kind, document));
                else Assert.True(GameProject.Buildable(document));
                Assert.False(await db.GameReleases.AnyAsync(r => r.GameId == copy.Id));
            });
            Assert.Equal(HttpStatusCode.Conflict,
                (await recipient.PostAsJsonAsync(path, accept with { title = "A different title" })).StatusCode);
            // Retirement prevents a fresh acceptance without confiscating or duplicating an earlier one.
            await api.DbAsync(db => new GameRetirement(db).RetireAsync(source, DateTimeOffset.UtcNow));
            var replay = await recipient.PostAsJsonAsync(path, accept);
            replay.EnsureSuccessStatusCode();
            Assert.Equal(copy.Id, (await replay.Content.ReadFromJsonAsync<GameDraft>())!.Id);
            Assert.Equal(HttpStatusCode.NotFound,
                (await recipient.PostAsJsonAsync(path, accept with { requestId = Guid.NewGuid() })).StatusCode);
        }
    }

    [PostgresFact]
    public async Task The_destination_must_have_room_and_a_current_editor_even_on_retry()
    {
        await using var api = await GameMediaApi.StartAsync();
        var workspace = api.Accounts.Team("quota", GameMediaApi.Owner, (Editor, WorkspaceRole.Editor));
        api.Accounts.Publish(workspace, limits: new() { ["games"] = 1 });
        await using var server = Server(api);
        await using var original = server.WithWebHostBuilder(b => b.UseTestSubject(GameMediaApi.Owner));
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
