using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

/// <summary>The titles that a person bought are a list of their own, whether or not they saved them.</summary>
public sealed class PurchasedTitlesPostgresTests
{
    /// <summary>What the operator sells, on every host that starts after a test puts it here.</summary>
    private readonly Dictionary<string, string?> sold = [];
    private TestAccounts? accounts;
    /// <summary>What Accounts answers instead of the purchases.</summary>
    private Func<HttpResponseMessage>? instead;

    private async Task<TeamPeople> StartAsync()
    {
        var people = await TeamPeople.CreateAsync((connection, subject, claims) =>
            new AyrportApiFactory(new(sold)
            {
                ["ConnectionStrings:Database"] = connection, ["Stories:Reading"] = "true", ["Stories:Discovery"] = "true",
                ["Catalog:EnabledKinds:0"] = "game", ["Catalog:EnabledKinds:1"] = "story", ["Catalog:EnabledKinds:2"] = "poem"
            }, configure: builder => builder.UseTestSubject(subject, claims)
                .ConfigureTestServices(services => services.AddSingleton(new StubAccounts(Reply).Transport))));
        accounts = people.Accounts;
        return people;
    }

    private HttpResponseMessage Reply(HttpRequestMessage request)
    {
        Assert.Equal((HttpMethod.Post, "/v1/commerce/purchases"), (request.Method, request.RequestUri!.AbsolutePath));
        using var stream = request.Content!.ReadAsStream();
        var body = JsonSerializer.Deserialize<JsonElement>(stream);
        Assert.Equal("ayrport", body.GetProperty("product").GetString());
        var subject = body.GetProperty("accountSub").GetString();
        return instead?.Invoke() ?? StubAccounts.Json(JsonSerializer.Serialize(new
        {
            resources = accounts!.Purchases.Where(bought => bought.Key.Subject == subject).OrderByDescending(bought => bought.Value)
                .Select(bought => bought.Key.Resource)
        }));
    }

    private static async Task<string[]> TitlesAsync(HttpClient client, string path)
    {
        var cards = (await client.GetFromJsonAsync<JsonElement>(path)).EnumerateArray().ToArray();
        Assert.All(cards, card => Assert.Equal(JsonValueKind.Null, card.GetProperty("purchase").ValueKind));
        return [.. cards.Select(card => card.GetProperty("title").GetString()!)];
    }

    [PostgresFact]
    public async Task What_a_person_bought_is_listed_the_latest_first_and_again_among_what_they_save()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "creator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var text = new EditionInput { Text = "The sea\nturns.", Excerpt = "The sea" };
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Waves");
        var linked = await PlayableGames.PoemAsync(db, workspace, GameAudience.Unlisted, "Tides", text);
        var mature = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Winter",
            story: new() { Author = "Ada", Language = "en", Minutes = 4 }, rating: new("mature", "Bereavement"));
        var closed = await PlayableGames.SeedAsync(db, workspace, GameAudience.Private, title: "Closed");
        var offline = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, published: false, title: "Offline");
        var hidden = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Hidden");
        await db.Games.Where(g => g.Id == hidden).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Free");
        var day = DateTimeOffset.UtcNow.AddDays(-10);
        foreach (var id in new[] { closed, mature, offline, linked, hidden, game })
            people.Accounts.Purchases[(TitleBinding.Resource(id), "buyer")] = day = day.AddDays(1);
        using var guest = people.Anonymous();
        using var reader = people.As("reader");
        using var buyer = people.As("buyer");

        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync("/api/purchases")).StatusCode);
        Assert.Empty(await TitlesAsync(reader, "/api/purchases"));
        Assert.Equal(["Waves", "Tides", "Winter"], await TitlesAsync(buyer, "/api/purchases"));
        // Only its name and its notice, as wherever a title with mature themes is listed.
        var notice = (await buyer.GetFromJsonAsync<JsonElement>("/api/purchases"))[2];
        Assert.Equal(("", "Bereavement"), (notice.GetProperty("description").GetString(), notice.GetProperty("contentNotes").GetString()));
        Assert.Empty(await TitlesAsync(buyer, "/api/bookmarks"));

        foreach (var id in new[] { mature, linked, game })
            Assert.Equal(HttpStatusCode.NoContent, (await buyer.PutAsJsonAsync($"/api/bookmarks/{id}", new { })).StatusCode);
        foreach (var id in new[] { closed, offline, hidden })
            Assert.Equal(HttpStatusCode.NotFound, (await buyer.PutAsJsonAsync($"/api/bookmarks/{id}", new { })).StatusCode);
        Assert.Equal(["Waves", "Tides", "Winter"], await TitlesAsync(buyer, "/api/bookmarks"));
        Assert.Equal(["Waves", "Tides", "Winter"], await TitlesAsync(buyer, "/api/purchases"));

        // A refund takes it from the one list, and what they saved stays.
        people.Accounts.Purchases.TryRemove((TitleBinding.Resource(game), "buyer"), out _);
        Assert.Equal(["Tides", "Winter"], await TitlesAsync(buyer, "/api/purchases"));
        Assert.Equal(["Waves", "Tides", "Winter"], await TitlesAsync(buyer, "/api/bookmarks"));

        // They keep what they bought in sight while nobody can open it this month.
        people.Accounts.Publish(workspace, limits: new() { ["monthly_delivery_mb"] = 0 });
        Assert.Equal(["Tides", "Winter"], await TitlesAsync(buyer, "/api/purchases"));
    }

    [PostgresFact]
    public async Task What_the_operator_sells_lists_every_title_that_the_purchase_opens()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        foreach (var (title, resource) in new[] { ("Waves", "pass"), ("Sand", "pass"), ("Wind", "other") })
            sold[$"Commerce:Resources:{await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: title)}"] = resource;
        people.Accounts.Purchases[("pass", "buyer")] = people.Accounts.Purchases[("gone", "buyer")] = DateTimeOffset.UtcNow;
        using var buyer = people.As("buyer");
        Assert.Equivalent(new[] { "Waves", "Sand" }, await TitlesAsync(buyer, "/api/purchases"), strict: true);
    }

    [PostgresFact]
    public async Task Without_an_answer_of_Accounts_nobody_is_told_that_they_bought_nothing()
    {
        await using var people = await StartAsync();
        using var buyer = people.As("buyer");
        foreach (var answer in new Func<HttpResponseMessage>[]
                 {
                     () => new(HttpStatusCode.ServiceUnavailable), () => new(HttpStatusCode.Forbidden), () => StubAccounts.Json("{}"),
                     () => StubAccounts.Json("""{"resources":[null]}"""), () => StubAccounts.Json("<html>")
                 })
        {
            instead = answer;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await buyer.GetAsync("/api/purchases")).StatusCode);
        }
        // This one has no marketplace.
        instead = () => new(HttpStatusCode.NotFound);
        Assert.Empty(await TitlesAsync(buyer, "/api/purchases"));
    }
}
