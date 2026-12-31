using System.Net;
using System.Text.Json;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Ai;
using Jagveer.Platform.Runtime.Workspaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ayrport.Application.Ai;

/// <summary>What a person's workspaces have on their plans, asked from Accounts every time.</summary>
public interface IWorkspacePlans
{
    /// <summary>Null: it isn't one of the person's workspaces.</summary>
    Task<WorkspaceEntitlements?> GetAsync(string subject, string workspaceId, CancellationToken ct = default);
}

/// <summary>How often each workspace asked the model in a day.</summary>
public interface IAiCallCounter
{
    /// <summary>Counts one more. False when the workspace has made <paramref name="most"/> already.</summary>
    Task<bool> CountAsync(string workspaceId, DateOnly day, int most, CancellationToken ct = default);

    /// <summary>One that never ran.</summary>
    Task ForgetAsync(string workspaceId, DateOnly day, CancellationToken ct = default);
}

/// <summary>
/// What a piece of work has asked the model for so far. It is charged together at the end, or not at all: <see cref="Charge"/> says that the
/// person has got something for it. Without that, leaving the block gives everything back, and after a crash Accounts does.
/// </summary>
public sealed class AiBill : IAsyncDisposable
{
    private readonly List<(UsageHold Hold, long Units)> _answers = [];
    private long _charged;

    /// <summary>In units of <see cref="AiRequests.Meter"/>.</summary>
    public long Units => _answers.Sum(answer => answer.Units);

    internal void Add(UsageHold hold, long units) => _answers.Add((hold, units));

    /// <param name="upTo">What <see cref="Units"/> was after the last answer that counts. The ones after it are given back.</param>
    public void Charge(long upTo = long.MaxValue) => _charged = upTo;

    public async ValueTask DisposeAsync()
    {
        var sum = 0L;
        foreach (var (hold, units) in _answers)
        {
            if ((sum += units) <= _charged) hold.Use(units);
            await hold.DisposeAsync();
        }
    }
}

/// <summary>
/// Asks the AI model for something a person wants now: when their plan has AI, within the workspace's limit for the day, paid
/// from its usage, and free when nothing usable comes back. What is asked and answered is never logged, or stored here.
/// </summary>
public sealed class AiRequests(IWorkspacePlans plans, IAiCallCounter calls, IUsageMeter meter, IAiClient ai, AiModels models,
    IOptions<AiLimits> limits, TimeProvider clock, ILogger<AiRequests> log)
{
    /// <summary>The meter in Accounts, as <c>deploy/product.json</c> names it.</summary>
    public const string Meter = "ai_tokens";

    /// <param name="input">The most tokens that the instruction and the prompt can take.</param>
    /// <param name="read">What the answer says, or null when it can't be used.</param>
    /// <param name="bill">What the answer costs goes there, and is held until the bill is settled.</param>
    /// <exception cref="ProblemException">Why there is no answer, in words for the person. It isn't on the bill.</exception>
    public async Task<T> AskAsync<T>(string subject, string workspaceId, AiRequest request, long input, Func<JsonElement, T?> read, AiBill bill,
        CancellationToken ct) where T : class
    {
        if (!models.Enabled) throw new FeatureDisabledException("ai");
        var plan = await plans.GetAsync(subject, workspaceId, ct) ?? throw new RuleException(404);
        plan.RequireFeature("ai", "This workspace's plan doesn't include AI.");

        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var most = plan.UsageUnlimited ? 0 : limits.Value.MaxModelCallsPerWorkspacePerDay;
        if (most > 0 && !await calls.CountAsync(workspaceId, day, most, ct))
            throw new RuleException(429, $"This workspace has asked the AI model {most} times today. Try again tomorrow.");

        // From here it runs to its end on the server, also when the person closes the tab: the provider charges for it either way.
        var id = Guid.NewGuid();
        var model = request.Model ?? models.Default;
        var units = model.Reserve(input, request.MaxOutput);
        var ran = false;
        UsageHold? unused = null;
        try
        {
            var hold = unused = await meter.ReserveAsync(workspaceId, subject, Meter, units, $"request-{id:N}", CancellationToken.None);
            var answer = await AskAsync(id, request with { Model = model }, () => ran = true);
            if (read(answer.Json) is not { } result) throw Useless(declined: false);

            // Never more than was held, which is the most it should take.
            var used = model.Weigh(answer.Usage) ?? units;
            if (used > units) log.LogWarning("AI request {Request} used {Units} units, more than the {Held} held. The rest isn't charged", id, used, units);
            bill.Add(hold, Math.Min(used, units));
            unused = null;
            return result;
        }
        finally
        {
            if (unused is not null) await unused.DisposeAsync();
            if (!ran && most > 0) await ForgetAsync(id, workspaceId, day);
        }
    }

    private async Task<AiAnswer> AskAsync(Guid id, AiRequest request, Action started)
    {
        try
        {
            var answer = await ai.AskAsync(request, CancellationToken.None);
            started();
            return answer;
        }
        catch (AiRefusedException refused)
        {
            log.LogWarning(refused, "AI request {Request} was refused", id);
            throw refused.StatusCode == HttpStatusCode.TooManyRequests
                ? new RuleException(429, "The AI provider's quota is used up for now. Try again later.")
                : new RuleException(503, "The AI provider refused this request. The app's log says why.");
        }
        catch (AiAnswerException useless)
        {
            started();
            // Its message then only names the provider's reason.
            if (useless.Declined) log.LogInformation("AI request {Request} was declined: {Reason}", id, useless.Message);
            throw Useless(useless.Declined);
        }
        catch (Exception error)
        {
            started();
            // Its message can hold an address or an answer.
            log.LogWarning("AI request {Request} ended without an answer ({Failure})", id, error.GetType().Name);
            throw new RuleException(503, "The AI model didn't finish this. You weren't charged for it. Try again.");
        }
    }

    private static RuleException Useless(bool declined) => new(422, declined
        ? "The AI model declined this. You weren't charged for it. Try once more, or ask in other words."
        : "The AI model didn't return anything usable. You weren't charged for it. Try something shorter.");

    private async Task ForgetAsync(Guid id, string workspaceId, DateOnly day)
    {
        try { await calls.ForgetAsync(workspaceId, day, CancellationToken.None); }
        catch (Exception error) { log.LogWarning(error, "AI request {Request} never ran, but still counts for today", id); }
    }
}
