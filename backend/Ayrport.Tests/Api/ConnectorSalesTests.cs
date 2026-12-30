using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>What an assistant sees of a title's price and sale. It changes neither.</summary>
public sealed class ConnectorSalesTests : ConnectorWorkshop
{
    protected override ConnectorApi Connect() => new()
    {
        Sale = resource => new
        {
            id = $"listing-{Guid.NewGuid():N}", product = "ayrport", resource, kind = "sale", state = "rejected", label = "Tide",
            amount = 350, currency = "usd", revision = 1, version = Guid.NewGuid(), fee = 35, seller = "ready", reason = "The excerpt is empty.",
            policy = new CreatorPolicy(1000, 99, 19999, 1000, 21, 14, 1)
        }
    };

    [PostgresFact]
    public async Task An_assistant_reads_what_a_title_costs_and_its_owner_also_where_the_sale_stands()
    {
        var titleId = (await Call("ayrport_save_poem", new { title = "Tide", text = "The sea turns." })).GetProperty("titleId").GetGuid();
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
}
