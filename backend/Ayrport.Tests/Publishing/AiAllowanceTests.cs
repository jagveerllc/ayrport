using Ayrport.Infrastructure.Accounts;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts.Problems;
using static Ayrport.Tests.Media.WorkMediaApi;

namespace Ayrport.Tests.Publishing;

/// <summary>What a workspace may ask the AI model for: its plan, and the requests of a day.</summary>
public sealed class AiAllowanceTests
{
    /// <summary>What Accounts says about plans is needed whole: a guess could give away what nobody pays for.</summary>
    [Theory]
    [InlineData("""{"sub":"media-owner","workspaces":[{"id":"ws_1"}]}""")]
    [InlineData("""{"sub":"somebody-else","workspaces":[]}""")]
    [InlineData("<html>")]
    public async Task An_answer_of_Accounts_that_cannot_be_read_grants_nothing(string body)
    {
        var plans = new WorkspacePlans(new WorkspaceClient(new StubAccounts(_ => StubAccounts.Json(body)).Transport, "ayrport"),
            StubAccounts.App, TimeProvider.System);
        await Assert.ThrowsAsync<AccountsUnavailableException>(() => plans.GetAsync(Owner, "ws_1"));
    }

    [PostgresFact]
    public async Task The_day_s_last_request_goes_to_one_of_those_who_ask_at_once()
    {
        await using var api = await StartAsync();
        var day = new DateOnly(2026, 12, 31);
        Task<bool> Count(string workspace, DateOnly on) => api.DbAsync(db => new AiCallCounter(db).CountAsync(workspace, on, 3));

        Assert.Equal(3, (await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Count("ws_a", day)))).Count(counted => counted));
        Assert.True(await Count("ws_b", day));
        Assert.True(await Count("ws_a", day.AddDays(1)));

        await api.DbAsync(db => new AiCallCounter(db).ForgetAsync("ws_a", day));
        Assert.True(await Count("ws_a", day));
        Assert.False(await Count("ws_a", day));
    }
}
