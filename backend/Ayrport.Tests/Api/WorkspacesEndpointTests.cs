using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

/// <summary><c>GET /api/workspaces</c> returns what Accounts lists.</summary>
public sealed class WorkspacesEndpointTests
{
    private static readonly string[] Fields =
        ["id", "slug", "name", "kind", "role", "canPublish", "paidThrough", "externalId", "entitlements"];

    [Fact]
    public async Task Workspaces_are_listed_as_Accounts_has_them()
    {
        var calls = new List<string>();
        await using var factory = AccountsFactory("player-1", request =>
        {
            calls.Add(request.RequestUri!.AbsolutePath);
            if (request.RequestUri.AbsolutePath == "/v1/entitlements/availability")
                return StubAccounts.Json("""
                    [{"workspaceId":"ws_cp_team","workspaceState":"active","canServe":true,"validUntil":"2026-12-01T00:00:00Z","permanent":false,
                      "limits":{"games":null,"published_games":null,"upload_bytes_mb":256,"retained_bytes_mb":51200,"monthly_delivery_mb":25600,"members":3}},
                     {"workspaceId":"ws_cp_me","workspaceState":"active","canServe":false,"permanent":false,
                      "limits":{"retained_bytes_mb":5120,"monthly_delivery_mb":5120}}]
                    """);
            return StubAccounts.Json("[{\"workspaceId\":\"ws_cp_team\",\"slug\":\"makers\",\"name\":\"Makers\",\"kind\":\"Team\"," +
                       "\"role\":\"Admin\",\"canPublish\":true,\"paidThrough\":\"2026-12-01T00:00:00Z\"}," +
                       "{\"workspaceId\":\"ws_cp_me\",\"slug\":\"me\",\"name\":\"Me\",\"kind\":\"Personal\"," +
                       "\"role\":\"Owner\",\"canPublish\":false,\"paidThrough\":null}]");
        });

        var response = await factory.CreateClient().GetAsync("/api/workspaces");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = body.RootElement.EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        foreach (var item in items)
            Assert.Equal(Fields, item.EnumerateObject().Select(p => p.Name));
        Assert.Equal(("ws_cp_team", "makers", "Makers", "Team", "Admin", true),
            (items[0].GetProperty("id").GetString(),
             items[0].GetProperty("slug").GetString(), items[0].GetProperty("name").GetString(),
             items[0].GetProperty("kind").GetString(), items[0].GetProperty("role").GetString(),
             items[0].GetProperty("canPublish").GetBoolean()));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            items[0].GetProperty("paidThrough").GetDateTimeOffset());
        Assert.Equal(("Personal", "Owner", false, JsonValueKind.Null),
            (items[1].GetProperty("kind").GetString(), items[1].GetProperty("role").GetString(),
             items[1].GetProperty("canPublish").GetBoolean(), items[1].GetProperty("paidThrough").ValueKind));
        // The Files page shows a plan's limits beside what is used, also for a workspace that can't publish.
        Assert.Equal([51200, 5120], items.Select(item =>
            item.GetProperty("entitlements").GetProperty("limits").GetProperty("retained_bytes_mb").GetInt32()));
        Assert.Equal(JsonValueKind.Null,
            items[0].GetProperty("entitlements").GetProperty("limits").GetProperty("games").ValueKind);
        // The test's own sign-in asks once before the endpoint does.
        Assert.Equal(["/v1/entitlements/workspaces", "/v1/entitlements/workspaces", "/v1/entitlements/availability"], calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "")]
    [InlineData(HttpStatusCode.OK, "[{\"workspaceId\":\"ws_cp\",\"slug\":\"s\",\"name\":\"n\",\"kind\":\"Guild\",\"role\":\"Owner\",\"canPublish\":true}]")]
    public async Task An_unavailable_or_invalid_answer_of_Accounts_is_503_and_grants_nothing(HttpStatusCode status, string reply)
    {
        await using var factory = AccountsFactory("player-1", _ => StubAccounts.Json(reply, status));
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/workspaces");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("accounts-unavailable",
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    private static AyrportApiFactory AccountsFactory(string subject, Func<HttpRequestMessage, HttpResponseMessage> reply) =>
        new(configure: builder => builder.UseTestSubject(subject)
            .ConfigureTestServices(services => services.AddSingleton(new StubAccounts(reply).Transport))) { Accounts = null };
}
