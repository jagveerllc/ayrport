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

    /// <summary>What is on <paramref name="part"/> is on this one from now on, and no longer there.</summary>
    public void Take(AiBill part)
    {
        _answers.AddRange(part._answers);
        part._answers.Clear();
    }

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

    /// <summary>What is counted here and in Accounts shares a connection to the database, so questions side by side begin one after the other.</summary>
    private readonly SemaphoreSlim door = new(1);

    /// <param name="input">The most tokens that the instruction and the prompt can take.</param>
    /// <param name="read">What the answer says, or null when it can't be used.</param>
    /// <param name="bill">What the answer costs goes there, and is held until the bill is settled.</param>
    /// <exception cref="ProblemException">Why there is no answer, in words for the person. It isn't on the bill.</exception>
    public Task<T> AskAsync<T>(string subject, string workspaceId, AiRequest request, long input, Func<JsonElement, T?> read, AiBill bill,
        CancellationToken ct) where T : class
    {
        var model = request.Model ?? models.Default;
        var units = model.Reserve(input, request.MaxOutput);
        return AskAsync(subject, workspaceId, units, async () =>
        {
            var answer = await ai.AskAsync(request with { Model = model }, CancellationToken.None);
            return (read(answer.Json) ?? throw new AiAnswerException("The answer can't be used.", answer.Usage), model.Weigh(answer.Usage) ?? units);
        }, bill, ct);
    }

    /// <summary>The same for a model that <see cref="IAiClient"/> can't ask.</summary>
    /// <param name="units">The most that the answer can cost.</param>
    /// <param name="ask">Asks it, and says what the answer costs. Questions with a bill each can run side by side.</param>
    public async Task<T> AskAsync<T>(string subject, string workspaceId, long units, Func<Task<(T Answer, long Units)>> ask, AiBill bill, CancellationToken ct)
    {
        if (!models.Enabled) throw new FeatureDisabledException("ai");
        var id = Guid.NewGuid();
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var (counted, ran) = (false, false);
        UsageHold? unused = null;
        try
        {
            await door.WaitAsync(ct);
            try
            {
                var plan = await plans.GetAsync(subject, workspaceId, ct) ?? throw new RuleException(404);
                plan.RequireFeature("ai", "This workspace's plan doesn't include AI.");
                var most = plan.UsageUnlimited ? 0 : limits.Value.MaxModelCallsPerWorkspacePerDay;
                if (most > 0 && !(counted = await calls.CountAsync(workspaceId, day, most, ct)))
                    throw new RuleException(429, $"This workspace has asked the AI model {most} times today. Try again tomorrow.");

                // From here it runs to its end on the server, also when the person closes the tab: the provider charges for it either way.
                unused = await meter.ReserveAsync(workspaceId, subject, Meter, units, $"request-{id:N}", CancellationToken.None);
            }
            finally { door.Release(); }

            var (answer, used) = await AskAsync(id, ask, () => ran = true);
            // Never more than was held, which is the most it should take.
            if (used > units) log.LogWarning("AI request {Request} used {Units} units, more than the {Held} held. The rest isn't charged", id, used, units);
            bill.Add(unused, Math.Min(used, units));
            unused = null;
            return answer;
        }
        finally
        {
            if (unused is not null) await unused.DisposeAsync();
            if (counted && !ran) await ForgetAsync(id, workspaceId, day);
        }
    }

    private async Task<T> AskAsync<T>(Guid id, Func<Task<T>> ask, Action started)
    {
        try
        {
            var answer = await ask();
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
        : "The AI model didn't return anything usable. You weren't charged for it. Try once more, or ask for something smaller.");

    private async Task ForgetAsync(Guid id, string workspaceId, DateOnly day)
    {
        await door.WaitAsync(CancellationToken.None);
        try { await calls.ForgetAsync(workspaceId, day, CancellationToken.None); }
        catch (Exception error) { log.LogWarning(error, "AI request {Request} never ran, but still counts for today", id); }
        finally { door.Release(); }
    }
}
