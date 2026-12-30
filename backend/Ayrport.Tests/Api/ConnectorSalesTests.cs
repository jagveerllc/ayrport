using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>What an assistant sees of a title's price and sale, and the one thing that it can change: the price of a draft.</summary>
public sealed class ConnectorSalesTests : ConnectorWorkshop
{
    protected override ConnectorApi Connect() => new()
    {
        Sale = (resource, kind) => new
        {
            id = $"listing-{Guid.NewGuid():N}", product = "ayrport", resource, kind, state = "rejected", label = "Tide",
            amount = 350, currency = "usd", revision = 1, version = Guid.NewGuid(), fee = 35, seller = "ready", reason = "The excerpt is empty.",
            policy = new CreatorPolicy(1000, 99, 19999, 1000, 21, 14, 1)
        }
    };

    [PostgresFact]
    public async Task An_assistant_reads_what_a_title_costs_and_its_owner_also_where_the_sale_stands()
    {
        var titleId = (await Call("ayrport_save_artifact", new { title = "Tide", files = new[] { new { path = "index.html", content = "<p>The sea turns.</p>" } } })).GetProperty("titleId").GetGuid();
        Task<JsonElement> Read() => Call("ayrport_title", new { titleId });
        Task Costs(bool paid, long cents) => DbAsync(db => db.Games.Where(g => g.Id == titleId).ExecuteUpdateAsync(set => set
            .SetProperty(g => g.CreatorSale, paid).SetProperty(g => g.CreatorPrice, cents).SetProperty(g => g.CreatorProduct, "ayrport")));
        static string? Price(JsonElement title) => title.GetProperty("price").GetString();

        var free = await Read();
        Assert.Equal("Free", Price(free.GetProperty("title")));
        Assert.Equal(JsonValueKind.Null, free.GetProperty("sale").ValueKind);
        await Costs(paid: false, 200);
        Assert.Equal("Free, with a tip of $2.00", Price((await Read()).GetProperty("title")));

        await Costs(paid: true, 350);
        var member = await Read();
        Assert.Equal("$3.50", Price(member.GetProperty("title")));
        Assert.Equal(JsonValueKind.Null, member.GetProperty("sale").ValueKind);
        Assert.Equal("$3.50", Price(Assert.Single((await Call("ayrport_titles", new { })).GetProperty("items").EnumerateArray())));

        api.Memberships.With(ConnectorApi.Team, ConnectorApi.Subject, WorkspaceRole.Owner);
        var sale = (await Read()).GetProperty("sale");
        Assert.Equal(("rejected", "The excerpt is empty.", "ready"),
            (sale.GetProperty("state").GetString(), sale.GetProperty("reason").GetString(), sale.GetProperty("seller").GetString()));
        api.SaleAnswers = false;
        Assert.Equal("unknown", (await Read()).GetProperty("sale").GetProperty("state").GetString());

        var stateToken = (await Read()).GetProperty("title").GetProperty("stateToken").GetString();
        Assert.Contains("has a price", await ConnectorApi.RefusalAsync(mcp, "ayrport_publish", new { titleId, stateToken, audience = "Public" }));
    }

    [PostgresFact]
    public async Task An_owners_assistant_sets_the_price_of_a_draft_that_was_never_public_and_makes_nothing_free()
    {
        var titleId = (await Call("ayrport_save_artifact", new { title = "Tide", files = new[] { new { path = "index.html", content = "<p>The sea turns.</p>" } } })).GetProperty("titleId").GetGuid();
        async Task<string?> Token() => (await Call("ayrport_title", new { titleId })).GetProperty("title").GetProperty("stateToken").GetString();
        async Task<string?> Price(decimal price) =>
            (await Call("ayrport_edit_title", new { titleId, stateToken = await Token(), price })).GetProperty("price").GetString();
        async Task Refused(string why, decimal price) =>
            Assert.Contains(why, await ConnectorApi.RefusalAsync(mcp, "ayrport_edit_title", new { titleId, stateToken = await Token(), price }));

        await Refused("Only an owner", 4.5m);
        api.Memberships.With(ConnectorApi.Team, ConnectorApi.Subject, WorkspaceRole.Owner);
        Assert.Equal("$4.50", await Price(4.5m));
        Assert.Equal("$3.00", await Price(3));
        foreach (var wrong in new[] { 0, -1, 2.555m }) await Refused("whole cents", wrong);
        foreach (var outside in new[] { 0.5m, 200 }) await Refused("Choose a price from $0.99 to $199.99", outside);

        // It stays a private draft at its last price, and publishing it is the owner's.
        await DbAsync(async db =>
        {
            var draft = await db.Games.AsNoTracking().SingleAsync(g => g.Id == titleId);
            Assert.Equal((true, 300L, false, GameAudience.Private), (draft.CreatorSale, draft.CreatorPrice, draft.IsPublished, draft.Audience));
        });
        Assert.Contains("has a price", await ConnectorApi.RefusalAsync(mcp, "ayrport_publish", new { titleId, stateToken = await Token(), audience = "Public" }));

        // Whoever got it for free before finds no price on it all of a sudden.
        await DbAsync(db => db.Games.Where(g => g.Id == titleId).ExecuteUpdateAsync(set => set
            .SetProperty(g => g.CreatorSale, false).SetProperty(g => g.CreatorPrice, 0).SetProperty(g => g.FirstPublishedAt, DateTimeOffset.UtcNow)));
        await Refused("never public", 3);
    }
}
