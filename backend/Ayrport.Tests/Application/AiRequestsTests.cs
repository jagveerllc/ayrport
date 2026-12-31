using System.Net;
using System.Text.Json;
using Ayrport.Application.Ai;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Ai;
using Jagveer.Platform.Runtime.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Application;

/// <summary>What a request to the AI model costs a workspace, and what refuses it before the model is asked.</summary>
public sealed class AiRequestsTests : IWorkspacePlans, IAiCallCounter, IUsageMeter
{
    private const string Person = "person", Workspace = "ws_1";
    private static readonly DateOnly Today = new(2026, 12, 31);

    private static readonly WorkspaceEntitlements WithAi = new("pro", new HashSet<string> { "ai" }, new Dictionary<string, int?>());

    private WorkspaceEntitlements? _plan = WithAi;
    private int _callsToday;
    private ProblemException? _nothingLeft;
    private readonly List<(string Workspace, string Person, string Meter, decimal Most)> _held = [];
    private readonly List<decimal> _charged = [];
    private int _givenBack;
    private readonly AiOptions _options = new()
    {
        Provider = AiProvider.OpenAI, BaseUrl = "https://ai.example.test/v1", Model = "plain",
        Models = [new() { Id = "large", UsageMultiplier = 3, OutputMultiplier = 5, CachedInputMultiplier = 1 }]
    };
    private readonly ScriptedAi _ai = new(_ => Answer(new(100, 20, 30)));

    private static AiAnswer Answer(AiUsage? usage) => new(JsonSerializer.SerializeToElement("a harbor"), usage);

    private AiModels Models => new(Options.Create(_options));

    private async Task<(string Answer, long Units)> AskAsync(AiModel? model = null, Func<JsonElement, string?>? read = null, bool good = true, CancellationToken ct = default)
    {
        await using var bill = new AiBill();
        var answer = await new AiRequests(this, this, this, _ai, Models, Options.Create(new AiLimits { MaxModelCallsPerWorkspacePerDay = 2 }),
                new FixedClock(new(2026, 12, 31, 23, 59, 0, TimeSpan.Zero)), NullLogger<AiRequests>.Instance)
            .AskAsync(Person, Workspace, new AiRequest("Do it", "{}", "draft", default, 1000) { Model = model }, 500,
                read ?? (json => json.GetString()), bill, ct);
        if (good) bill.Charge();
        return (answer, bill.Units);
    }

    [Fact]
    public async Task An_answer_of_work_that_fails_later_is_given_back()
    {
        await AskAsync(good: false);
        Assert.Equal((1, 0, 1), (_held.Count, _charged.Count, _givenBack));
    }

    [Fact]
    public async Task An_answer_costs_what_the_model_used_with_the_weights_of_that_model()
    {
        Assert.Equal(("a harbor", 130), await AskAsync());
        Assert.Equal(("a harbor", 80 * 3 + 20 * 1 + 30 * 5), await AskAsync(Models.Choose("large")));

        Assert.Equal([(Workspace, Person, "ai_tokens", 1500m), (Workspace, Person, "ai_tokens", 500 * 3 + 1000 * 5)], _held);
        Assert.Equal([130m, 80 * 3 + 20 * 1 + 30 * 5], _charged);
        Assert.Equal(["plain", "large"], _ai.Requests.Select(r => r.Model!.Id));
        Assert.Equal((2, 0), (_callsToday, _givenBack));
    }

    [Theory]
    [InlineData(null)] // The provider didn't say what it used.
    [InlineData(90_000)] // More than the most that it should take.
    public async Task What_was_held_is_the_most_that_an_answer_costs(int? output)
    {
        _ai.Reply = _ => Answer(output is { } tokens ? new(100, 0, tokens) : null);
        await AskAsync();
        Assert.Equal([1500m], _charged);
    }

    [Fact]
    public async Task Without_AI_on_the_plan_nothing_is_held_and_nobody_is_asked()
    {
        _plan = WithAi with { Features = new HashSet<string>() };
        var error = await Assert.ThrowsAsync<FeatureNotIncludedException>(() => AskAsync());
        Assert.Equal((402, "feature-not-included"), (error.Status, error.Code));

        _plan = null;
        Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => AskAsync())).Status);

        _options.Provider = AiProvider.None;
        await Assert.ThrowsAsync<FeatureDisabledException>(() => AskAsync());
        Assert.Equal((0, 0, 0), (_held.Count, _ai.Requests.Count, _callsToday));
    }

    [Fact]
    public async Task The_day_s_limit_counts_what_ran_and_not_what_never_started()
    {
        _nothingLeft = new UsageLimitException("No usage left.", new Dictionary<string, string>());
        Assert.Same(_nothingLeft, await Assert.ThrowsAsync<UsageLimitException>(() => AskAsync()));
        _nothingLeft = null;
        _ai.Reply = _ => throw new AiRefusedException("quota", HttpStatusCode.TooManyRequests);
        Assert.Equal(429, (await Assert.ThrowsAsync<RuleException>(() => AskAsync())).Status);
        _ai.Reply = _ => throw new AiRefusedException("key", HttpStatusCode.Unauthorized);
        Assert.Equal(503, (await Assert.ThrowsAsync<RuleException>(() => AskAsync())).Status);
        Assert.Equal(0, _callsToday);

        // Free, but the provider may have done the work.
        _ai.Reply = _ => throw new HttpRequestException("https://ai.example.test/v1 went away");
        var unknown = await Assert.ThrowsAsync<RuleException>(() => AskAsync());
        Assert.Equal(503, unknown.Status);
        Assert.DoesNotContain("example.test", unknown.Message);
        _ai.Reply = _ => throw new AiAnswerException("cut off", new(100, 0, 1000));
        Assert.Equal(422, (await Assert.ThrowsAsync<RuleException>(() => AskAsync())).Status);
        Assert.Equal(2, _callsToday);

        var asked = _ai.Requests.Count;
        var limit = await Assert.ThrowsAsync<RuleException>(() => AskAsync());
        Assert.Equal((429, true), (limit.Status, limit.Message.Contains("2 times today")));
        Assert.Equal(asked, _ai.Requests.Count);
        Assert.Empty(_charged);
        Assert.Equal(4, _givenBack);
    }

    [Fact]
    public async Task A_workspace_with_unlimited_usage_has_no_limit_for_the_day()
    {
        _plan = WithAi with { Limits = new Dictionary<string, int?> { ["usage"] = null } };
        foreach (var _ in Enumerable.Range(0, 3)) await AskAsync();
        Assert.Equal((0, 3), (_callsToday, _charged.Count));
    }

    [Fact]
    public async Task An_answer_that_the_app_cannot_use_is_free()
    {
        var error = await Assert.ThrowsAsync<RuleException>(() => AskAsync(read: _ => null));
        Assert.Equal((422, true), (error.Status, error.Message.Contains("weren't charged")));
        Assert.Equal((0, 1), (_charged.Count, _givenBack));
    }

    [Theory]
    [InlineData(AiProvider.None, null, true)]
    [InlineData(AiProvider.OpenAI, null, false)] // Studio says a price before the click.
    [InlineData(AiProvider.OpenAI, -1, false)]
    [InlineData(AiProvider.OpenAI, 0, true)]
    [InlineData(AiProvider.OpenAI, 2, true)]
    public void A_model_needs_a_price(AiProvider provider, int? price, bool right)
    {
        _options.Provider = provider;
        Assert.Equal(right, new AiLimitsValidator(Options.Create(_options)).Validate(null, new() { TokenPricePerMillionUsd = price }).Succeeded);
    }

    [Fact]
    public async Task A_person_who_leaves_does_not_stop_what_has_begun()
    {
        using var tab = new CancellationTokenSource();
        _ai.Reply = _ =>
        {
            tab.Cancel();
            return Answer(new(100, 0, 30));
        };
        await AskAsync(ct: tab.Token);
        Assert.Equal([130m], _charged);
    }

    Task<WorkspaceEntitlements?> IWorkspacePlans.GetAsync(string subject, string workspaceId, CancellationToken ct)
    {
        Assert.Equal((Person, Workspace), (subject, workspaceId));
        return Task.FromResult(_plan);
    }

    Task<bool> IAiCallCounter.CountAsync(string workspaceId, DateOnly day, int most, CancellationToken ct)
    {
        Assert.Equal((Workspace, Today), (workspaceId, day));
        return Task.FromResult(_callsToday < most && ++_callsToday > 0);
    }

    Task IAiCallCounter.ForgetAsync(string workspaceId, DateOnly day, CancellationToken ct)
    {
        Assert.Equal((Workspace, Today), (workspaceId, day));
        _callsToday--;
        return Task.CompletedTask;
    }

    Task<UsageHold> IUsageMeter.ReserveAsync(string workspaceId, string accountSub, string meter, decimal quantity, string operation, CancellationToken ct)
    {
        if (_nothingLeft is { } problem) throw problem;
        _held.Add((workspaceId, accountSub, meter, quantity));
        return Task.FromResult(new UsageHold(this, operation, DateTimeOffset.MaxValue));
    }

    Task<bool> IUsageMeter.CommitAsync(string holdId, decimal quantity)
    {
        _charged.Add(quantity);
        return Task.FromResult(true);
    }

    Task IUsageMeter.ReleaseAsync(string holdId)
    {
        _givenBack++;
        return Task.CompletedTask;
    }

    Task<DateTimeOffset?> IUsageMeter.ExtendAsync(string holdId, int minutes, CancellationToken ct) => throw new NotSupportedException();

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
