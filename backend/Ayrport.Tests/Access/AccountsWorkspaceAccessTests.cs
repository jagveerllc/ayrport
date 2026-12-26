using System.Net;
using System.Text.Json;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Accounts;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Problems;
using Microsoft.EntityFrameworkCore;
using static Ayrport.Tests.TestSupport.StubAccounts;

namespace Ayrport.Tests.Access;

public sealed class AccountsWorkspaceAccessTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Rights_end_at_the_earliest_boundary_and_are_asked_on_every_call()
    {
        var calls = 0;
        var access = Create(_ =>
        {
            calls++;
            return Json("[" + Serving("ws_creator", validUntil: "2026-11-02T13:00:00Z") + "]");
        });

        var right = await RightAsync(access, "ws_creator");
        Assert.True(right.IsActiveAt(Now));
        Assert.False(right.IsActiveAt(Now.AddHours(1)));
        Assert.Equal(2, right.Limit("games"));
        await RightAsync(access, "ws_creator");
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_caller_that_leaves_is_not_an_outage()
    {
        using var left = new CancellationTokenSource();
        var access = Create(_ =>
        {
            left.Cancel();
            throw new TaskCanceledException();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => access.GetManyAsync(["ws_creator"], left.Token));
        await Assert.ThrowsAsync<AccountsUnavailableException>(() => access.GetManyAsync(["ws_creator"]));
    }

    [Fact]
    public async Task Only_an_active_workspace_can_lapse_and_permanent_grants_need_no_payment()
    {
        var access = Create(_ => Json($$"""
            [
              {{Serving("manual")}},
              {{Serving("trial", validUntil: "2026-11-02T13:00:00Z")}},
              {"workspaceId":"revoked","workspaceState":"active","canServe":false,"limits":{} },
              {"workspaceId":"gone","workspaceState":"deleted","canServe":false,"limits":{} },
              {"workspaceId":"lost","workspaceState":"unknown","canServe":false,"limits":{} },
              {"workspaceId":"held","workspaceState":"suspended","canServe":false,"limits":{} }
            ]
            """));
        string[] ids = ["manual", "trial", "revoked", "gone", "lost", "held"];
        var rights = await access.GetManyAsync(ids);
        Assert.True(rights["manual"]!.IsActiveAt(Now.AddYears(2)));
        Assert.True(rights["trial"]!.IsActiveAt(Now));
        Assert.False(rights["trial"]!.IsActiveAt(Now.AddHours(1)));
        var states = await access.GetStandingsAsync(ids, Now.AddHours(49));
        Assert.Equal(["revoked", "trial"], states.Where(s => s.Value.Ended).Select(s => s.Key).Order());
        Assert.All(new[] { "gone", "lost", "held" }, id => Assert.True(states[id].Unconfirmed));
    }

    /// <summary>
    /// A null limit means "unlimited", so an answer without its limits would quietly lift every limit: it fails closed,
    /// like every answer that is incomplete or contradicts itself.
    /// </summary>
    [Theory]
    [InlineData("""{"workspaceId":"ws","workspaceState":"deleted","canServe":true,"permanent":true,"limits":{}}""")]
    [InlineData("""{"workspaceId":"ws","workspaceState":"unknown","canServe":true,"permanent":true,"limits":{}}""")]
    [InlineData("""{"workspaceId":"ws","workspaceState":"invalid","canServe":true,"permanent":true,"limits":{}}""")]
    [InlineData("""{"workspaceId":"ws","workspaceState":"active","workspaceState":"deleted","canServe":false,"limits":{}}""")]
    [InlineData("""{"workspaceId":"ws","workspaceState":"deleted","limits":{}}""")]
    [InlineData("""{"workspaceId":"ws","workspaceState":"deleted","canServe":false,"paidThrough":"2026-12-01T00:00:00Z","limits":{}}""")]
    [InlineData("""{"workspaceId":"ws","workspaceState":"active","canServe":true,"permanent":true,"limits":{"games":10}}""")]
    [InlineData("""{"workspaceId":"ws","workspaceState":"active","canServe":true,"permanent":true,"limits":{"games":-1}}""")]
    [InlineData("""{"workspaceId":"ws","workspaceState":"active","canServe":true,"permanent":true}""")]
    [InlineData("""{"workspaceId":"ws","workspaceState":"active","canServe":true,"permanent":true,"limits":null}""")]
    public async Task An_inconsistent_or_incomplete_decision_neither_serves_nor_cleans_up(string row)
    {
        var access = Create(_ => Json("[" + row + "]"));
        await Assert.ThrowsAsync<AccountsUnavailableException>(() => access.GetManyAsync(["ws"]));
        await Assert.ThrowsAsync<AccountsUnavailableException>(() => access.GetStandingsAsync(["ws"], Now));
    }

    [Fact]
    public async Task An_explicitly_unlimited_limit_is_not_missing()
    {
        var right = await RightAsync(Create(_ => Json("""
            [{"workspaceId":"ws","workspaceState":"active","canServe":true,
              "permanent":true,"limits":{"games":10,"published_games":5,
              "upload_bytes_mb":100,"retained_bytes_mb":500,"monthly_delivery_mb":null,"members":null}}]
            """)), "ws");
        Assert.True(right.IsActiveAt(Now));
        Assert.Null(right.Limit("monthly_delivery_mb"));
    }

    [Fact]
    public async Task More_than_100_workspaces_take_one_call_per_100_and_none_may_be_left_out()
    {
        var calls = new List<int>();
        var access = Create(request =>
        {
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result);
            var ids = body.RootElement.GetProperty("workspaceIds").EnumerateArray().Select(x => x.GetString()!).ToList();
            calls.Add(ids.Count);
            return Json("[" + string.Join(",", ids.Where(id => id != "ws_left_out").Select(id => Serving(id))) + "]");
        });

        var rights = await access.GetManyAsync(Enumerable.Range(0, 250).Select(i => "ws_" + i).ToArray());

        Assert.Equal(250, rights.Count);
        Assert.Equal([100, 100, 50], calls);
        await Assert.ThrowsAsync<AccountsUnavailableException>(() => access.GetManyAsync(["ws_a", "ws_left_out"]));
    }

    [Fact]
    public async Task A_membership_is_the_current_role_and_someone_else_has_none()
    {
        var found = true;
        var access = Create(_ => found ? Json("""{"workspaceId":"ws_creator","role":"Viewer"}""") : new(HttpStatusCode.NotFound));

        Assert.Equal(WorkspaceRole.Viewer, (await access.GetAsync("ws_creator", "player"))?.Role);
        found = false;
        Assert.Null(await access.GetAsync("ws_creator", "player"));
    }

    /// <summary>Accounts is built against these exact requests, so a refactor must not change a path, a method or a body.</summary>
    [Fact]
    public async Task Every_call_sends_the_unchanged_wire_request()
    {
        var sent = new List<(string Method, string Uri, string? Authorization, string? Body)>();
        var access = Create(request =>
        {
            sent.Add((request.Method.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(),
                request.Content?.ReadAsStringAsync().GetAwaiter().GetResult()));
            return request.RequestUri.AbsolutePath switch
            {
                "/v1/entitlements/workspaces" => Json("""
                    [{"workspaceId":"ws_creator","slug":"creator","name":"Creator","kind":"Personal","role":"Owner",
                      "canPublish":true,"paidThrough":"2026-12-01T00:00:00Z"}]
                    """),
                "/v1/entitlements/availability" => Json("[" + Serving("ws_a") + "," + Serving("ws_b") + "]"),
                "/v1/entitlements/resolve" => Json("""{"workspaceId":"ws_creator","role":"Admin"}"""),
                _ => new(HttpStatusCode.NotFound)
            };
        });

        Assert.Equal("creator", Assert.Single(await access.ListAsync("player-1")).Slug);
        Assert.Equal(2, (await access.GetManyAsync(["ws_a", "ws_b", "ws_a"])).Count);
        Assert.Equal(WorkspaceRole.Admin, (await access.GetAsync("ws_creator", "player-1"))?.Role);

        Assert.Equal(
        [
            ("POST", ApiUrl + "v1/entitlements/workspaces", "Bearer service-token",
                """{"product":"ayrport","accountSub":"player-1"}"""),
            ("POST", ApiUrl + "v1/entitlements/availability", "Bearer service-token",
                """{"product":"ayrport","workspaceIds":["ws_a","ws_b"]}"""),
            ("POST", ApiUrl + "v1/entitlements/resolve", "Bearer service-token",
                """{"product":"ayrport","workspaceId":"ws_creator","accountSub":"player-1","capability":"publish_games"}""")
        ], sent);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "")]
    [InlineData(HttpStatusCode.Unauthorized, "")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, """[{"workspaceId":"ws_creator","slug":"","name":"x","kind":"Team","role":"Owner","canPublish":true}]""")]
    [InlineData(HttpStatusCode.OK, """[{"workspaceId":"ws_creator","slug":"c","name":"x","kind":"Guild","role":"Owner","canPublish":true}]""")]
    [InlineData(HttpStatusCode.OK, """[{"workspaceId":"ws_creator","slug":"c","name":"x","kind":"Team","role":"Superuser","canPublish":true}]""")]
    public async Task An_unusable_answer_grants_nothing(HttpStatusCode status, string body)
    {
        var access = Create(_ => Json(body, status));
        await Assert.ThrowsAsync<AccountsUnavailableException>(() => access.ListAsync("player"));
        await Assert.ThrowsAsync<AccountsUnavailableException>(() => access.GetManyAsync(["ws_creator"]));
        await Assert.ThrowsAsync<AccountsUnavailableException>(() => access.GetAsync("ws_creator", "player"));
    }

    private static AccountsWorkspaceAccess Create(Func<HttpRequestMessage, HttpResponseMessage> reply) =>
        new(new StubAccounts(reply).Transport, App);

    private static async Task<PublishingEntitlement> RightAsync(AccountsWorkspaceAccess access, string workspaceId) =>
        (await access.GetManyAsync([workspaceId]))[workspaceId]!;

    /// <summary>One workspace that may serve, as Accounts answers it: without an end date it is permanent.</summary>
    private static string Serving(string id, string? validUntil = null) => $$"""
        {"workspaceId":"{{id}}","workspaceState":"active","canServe":true,"permanent":{{(validUntil is null ? "true" : "false")}},
         "paidThrough":null,"validUntil":{{(validUntil is null ? "null" : $"\"{validUntil}\"")}},"endedAt":null,
         "limits":{"games":2,"published_games":2,"upload_bytes_mb":50,"retained_bytes_mb":300,"monthly_delivery_mb":1024,"members":3} }
        """;
}
