using System.Security.Cryptography;
using Administration.Application;
using Administration.Domain;
using Administration.Infrastructure;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Ayrport.AdministrationInterop;

public sealed class CurationTests
{
    // Preserve the real wire format, signature and server admission checks without network traffic.
    private sealed class Transport(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    [Fact]
    public async Task Signed_selection_retries_once_and_rejects_unauthorized_and_stale_edits()
    {
        const string curator = "curator";
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await using var people = await TeamPeople.CreateAsync((connection, subject, claims) => new AyrportApiFactory(
            new()
            {
                ["Administration:Enabled"] = "true",
                ["Administration:Subjects:0"] = curator,
                ["Administration:SigningKey"] = key,
                ["ConnectionStrings:Database"] = connection
            },
            configure: builder => builder.UseTestSubject(subject, claims)));
        await using var db = people.Db();
        var workspace = people.Accounts.Team("works", "editor");
        people.Accounts.Publish(workspace);
        var title = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Interoperable");
        await PlayableGames.PictureAsync(db, title);

        using var handler = people.Host(null!).Server.CreateHandler();
        var client = new ProviderClient(new Transport(handler), TimeProvider.System);
        var provider = new Provider
        {
            Id = "ayrport",
            Origin = "https://provider.invalid",
            SigningKey = key,
            Grants =
            [
                new() { Subject = curator, Permissions = ["titles.read", "titles.feature", "titles.unfeature"] },
                // Granted by the console only. The product must independently deny this subject.
                new() { Subject = "unassigned", Permissions = ["titles.read", "titles.feature"] }
            ],
            // Reviewed titles-only capability set, independent of the server response.
            ManifestSha256 = "d3d3aa7ae4130d89db2b4466f7de101faa0086dc7187ba7c4c5158b43a3be6bc"
        };
        var manifest = await client.Discover(provider, curator, default);
        var resource = Assert.Single(manifest.Resources);
        async Task<Item> Load()
        {
            var page = await client.List(provider, curator, resource.Id, "Interoperable", null, null, default);
            return Assert.Single(page.ForOperator(resource, resource).Items);
        }

        var item = await Load();
        Assert.Equal(title, Guid.Parse(item.Id));
        var command = new Change(item.Id, item.Revision, "Featured for winter", Guid.NewGuid());
        var denied = await Assert.ThrowsAsync<Rejection>(() =>
            client.Change(provider, "unassigned", resource.Id, "feature", command, default));
        Assert.Equal(403, denied.Status);
        Assert.False(await db.Games.AnyAsync(g => g.IsFeatured));

        var first = await client.Change(provider, curator, resource.Id, "feature", command, default);
        Assert.Equal(first, await client.Change(provider, curator, resource.Id, "feature", command, default));
        var stale = await Assert.ThrowsAsync<Rejection>(() => client.Change(provider, curator, resource.Id,
            "feature", command with { RequestId = Guid.NewGuid() }, default));
        Assert.Equal(409, stale.Status);
        Assert.True(await db.Games.AnyAsync(g => g.IsFeatured));

        var selected = await Load();
        Assert.Equal(first.Revision, selected.Revision);
        Assert.Contains("unfeature", selected.Actions);
        await client.Change(provider, curator, resource.Id, "unfeature",
            command with { Revision = selected.Revision, RequestId = Guid.NewGuid() }, default);
        Assert.False(await db.Games.AnyAsync(g => g.IsFeatured));
        Assert.Equal(2, await db.FeatureReceipts.CountAsync());

        Assert.Contains(resource.Views!, view => view.Id == "retired");
        await db.Games.Where(g => g.Id == title).ExecuteUpdateAsync(set =>
            set.SetProperty(g => g.CreatorProduct, provider.Id).SetProperty(g => g.CreatorSale, true));
        Assert.True(await new GameRetirement(db).RetireAsync(title, DateTimeOffset.UtcNow));
        var retired = await client.List(provider, curator, resource.Id, null, "retired", null, default);
        var loss = Assert.Single(retired.ForOperator(resource, resource).Items);
        Assert.Equal($"ayrport title-{title:N}", loss.Values["title"]);
        Assert.Empty(loss.Actions);
    }
}
