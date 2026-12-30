using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
            var made = await pending[0].Content.ReadFromJsonAsync<GameDraft>(GameMediaApi.Json);
            var copy = (await pending[1].Content.ReadFromJsonAsync<GameDraft>(GameMediaApi.Json))!;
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
            Assert.Equal(copy.Id, (await replay.Content.ReadFromJsonAsync<GameDraft>(GameMediaApi.Json))!.Id);
            Assert.Equal(HttpStatusCode.NotFound,
                (await recipient.PostAsJsonAsync(path, accept with { requestId = Guid.NewGuid() })).StatusCode);
        }
    }

    [PostgresFact]
    public async Task Account_erasure_cannot_scrub_an_offer_during_the_destination_recheck()
    {
        await using var api = await GameMediaApi.StartAsync();
        await using var server = Server(api);
        await using var host = server.WithWebHostBuilder(b => b.UseTestSubject(GameMediaApi.Owner));
        using var owner = host.CreateClient();
        var offer = await GrantAsync(owner, api, await SeedAsync(api));
        var grant = offer.GrantId!.Value;
        var deletion = new PlayerDataScope(GameMediaApi.Owner, null, AccountDeleted: true);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var sources = scope.ServiceProvider.GetRequiredService<RemixSources>();
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            // Pause after the eligibility check, at the point when rechecking the destination can yield.
            Assert.NotNull(await sources.ReadAsync(grant, forUpdate: true, default));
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
        Assert.Null(await sources.ReadAsync(grant, forUpdate: false, default));
    }

    [PostgresFact]
    public async Task Withdrawal_serializes_against_a_copy_and_only_stops_later_creations()
    {
        await using var api = await GameMediaApi.StartAsync();
        var workspace = api.Accounts.Team("receiver", Editor);
        api.Accounts.Publish(workspace);
        await using var server = Server(api);
        await using var original = server.WithWebHostBuilder(b => b.UseTestSubject(GameMediaApi.Owner));
        await using var other = server.WithWebHostBuilder(b => b.UseTestSubject(Editor));
        using var owner = original.CreateClient();
        using var editor = other.CreateClient();
        var source = await SeedAsync(api);
        var offer = await GrantAsync(owner, api, source);
        var request = new { offer.GrantId, offer.Digest, offer.TermsVersion, title = "Race", accepted = true, requestId = Guid.NewGuid() };
        var target = $"/api/workspaces/{workspace}/remixes";
        var race = await Task.WhenAll(
            editor.PostAsJsonAsync(target, request),
            owner.DeleteAsync($"/api/workspaces/{api.WorkspaceId}/games/{source}/remix?grantId={offer.GrantId}"));
        race[1].EnsureSuccessStatusCode();
        Assert.True(race[0].StatusCode is HttpStatusCode.Created or HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.NotFound, (await editor.PostAsJsonAsync(target, request with { requestId = Guid.NewGuid() })).StatusCode);
        var expected = race[0].StatusCode == HttpStatusCode.Created ? 1 : 0;
        await api.DbAsync(async db =>
        {
            Assert.Equal(expected, await db.Games.CountAsync(g => g.WorkspaceId == workspace));
            Assert.Equal(expected, await db.RemixCopies.CountAsync(c => c.WorkspaceId == workspace));
            Assert.Equal(expected, await db.WorkDrafts.CountAsync(d => db.Games.Any(g => g.WorkspaceId == workspace && g.Id == d.GameId)));
        });
    }

    [PostgresFact]
    public async Task The_destination_must_have_room_and_a_current_editor_even_on_retry()
    {
        await using var api = await GameMediaApi.StartAsync();
        var workspace = api.Accounts.Team("quota", GameMediaApi.Owner, (Editor, WorkspaceRole.Admin));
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
