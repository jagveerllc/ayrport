using System.Net;
using Ayrport.Api.Storage;
using Ayrport.Application.Players;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using static Ayrport.Tests.Media.GameMediaApi;

namespace Ayrport.Tests.Media;

public sealed partial class MediaJobTests
{
    private static readonly ProviderLimit Wide = new() { Requests = 10, Concurrent = 5, Tokens = 1000 };

    private static ProviderAdmission AdmissionFor(AyrportDbContext db, ProviderBudget budget) =>
        new(db, NullLogger<ProviderAdmission>.Instance, budget);

    [PostgresFact]
    public async Task Media_and_assistant_contend_for_one_shared_USD_allowance()
    {
        await using var api = await StartAsync();
        await using var test = await Scenario.OpenAsync(api, costLimit: "100", concurrency: "2");
        var budget = new ProviderBudget { InstallationMicros = 100, WorkspaceMicros = 100, PersonMicros = 100 };
        var media = test.SendAsync(test.Next());
        var assistant = api.DbAsync(db => AdmissionFor(db, budget).ReserveAsync(Owner, api.WorkspaceId,
            "assistant", Guid.NewGuid(), 100, Wide, Wide, Wide, default, 100));
        await Task.WhenAll(media, assistant);
        using var response = await media;
        if ((await assistant).Receipt != null) Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        else
        {
            Assert.True((await assistant).RetryAfter > 0);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            await test.RunAsync();
            Assert.Single(test.Orders);
        }
    }

    [PostgresFact]
    public async Task USD_caps_span_operations_and_workspaces_and_only_verified_receipts_refund_unused_budget()
    {
        await using var api = await StartAsync();
        var budget = new ProviderBudget { InstallationMicros = 200, WorkspaceMicros = 120, PersonMicros = 100 };
        Task<Admission> Reserve(string actor, string workspace, long amount, string operation = "assistant") =>
            api.DbAsync(db => AdmissionFor(db, budget).ReserveAsync(actor, workspace, operation, Guid.NewGuid(),
                100, Wide, Wide, Wide, default, amount));
        Task Settle(string receipt, long? amount) => api.DbAsync(db => AdmissionFor(db, budget)
            .SettleAsync(receipt, 10, default, amount));

        var first = (await Reserve("one", "a", 100)).Receipt!;
        Assert.NotNull(first);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Settle(first, -1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Settle(first, 101));
        Assert.True((await Reserve("one", "b", 1, "tool")).RetryAfter > 0);
        await Settle(first, 80);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Settle(first, 0));
        var uncertain = (await Reserve("one", "b", 20, "tool")).Receipt!;
        await Settle(uncertain, null);
        Assert.True((await Reserve("one", "c", 1)).RetryAfter > 0);
        Assert.True((await Reserve("two", "a", 41)).RetryAfter > 0);
        Assert.NotNull((await Reserve("two", "a", 40)).Receipt);
        Assert.NotNull((await Reserve("three", "b", 60)).Receipt);
        Assert.True((await Reserve("four", "c", 1)).RetryAfter > 0);
    }

    [PostgresFact]
    public async Task UTC_rollover_carries_live_leases_and_keeps_receipts_replay_proof()
    {
        await using var api = await StartAsync();
        var budget = new ProviderBudget { InstallationMicros = 100, WorkspaceMicros = 100, PersonMicros = 100 };
        Task<Admission> Reserve(Guid request) => api.DbAsync(db => AdmissionFor(db, budget)
            .ReserveAsync("one", "a", "assistant", request, 100, Wide, Wide, Wide, default, 100));
        var key = Guid.NewGuid();
        var first = await Reserve(key);
        Assert.NotNull(first.Receipt);
        await api.DbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE "ProviderReservations" SET "Started" = now() - interval '1 day'
            """));
        Assert.True((await Reserve(Guid.NewGuid())).RetryAfter > 0);
        await api.DbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE "ProviderReservations" SET "Lease" = now() - interval '1 minute'
            """));
        Assert.Equal(new Admission(null), await Reserve(key));
        Assert.NotNull((await Reserve(Guid.NewGuid())).Receipt);
    }

    [PostgresFact]
    public async Task Token_limits_survive_lease_expiry_and_personal_data_erasure_until_account_deletion()
    {
        await using var api = await StartAsync();
        var last = new ProviderLimit { Requests = 3, Concurrent = 2, Tokens = 100 };
        var budget = new ProviderBudget { InstallationMicros = 1000, WorkspaceMicros = 1000, PersonMicros = 1000 };
        Task<Admission> Reserve(string workspace) => api.DbAsync(db => AdmissionFor(db, budget)
            .ReserveAsync("one", workspace, "draft", Guid.NewGuid(), 100, Wide, Wide, last, default, 100));
        var results = await Task.WhenAll(Reserve("a"), Reserve("b"));
        var admitted = Assert.Single(results, r => r.Receipt != null);
        Assert.Single(results, r => r.RetryAfter > 0);
        await api.DbAsync(db => new PlayerDataEraser(db).EraseAsync(new PlayerDataScope("one", null)));
        Assert.True((await Reserve("b")).RetryAfter > 0);
        await api.DbAsync(db => AdmissionFor(db, budget).SettleAsync(admitted.Receipt!, 0, default, 0));
        var next = await Reserve("a");
        Assert.NotNull(next.Receipt);
        await api.DbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE "ProviderReservations" SET "Lease" = now() - interval '1 minute' WHERE "Receipt" = {next.Receipt}
            """));
        Assert.True((await Reserve("a")).RetryAfter > 0);
        await api.DbAsync(db => new AccountEraser(new PlayerDataEraser(db)).EraseAsync("one", default));
        Assert.Equal(0L, await api.DbAsync(db => db.Database.SqlQuery<long>($"""
            SELECT count("Person") AS "Value" FROM "ProviderReservations"
            """).SingleAsync()));
    }
}
