using Ayrport.Application.Ai;
using Ayrport.Application.Works;
using Jagveer.Platform.Runtime.Ai;
using Microsoft.Extensions.Options;

namespace Ayrport.Application.Asks;

/// <summary>What an ask costs the workspace, in US dollars.</summary>
/// <param name="About">What one like it usually costs, with the repairs that are usually needed.</param>
/// <param name="Most">It never costs more: every question and repair, each with the longest answer.</param>
public sealed record AskPrice(string Model, decimal About, decimal Most);

/// <summary>What an ask will cost, said before it is sent.</summary>
public sealed class AskPrices(AiModels models, IOptions<AiLimits> limits)
{
    /// <summary>
    /// Tokens of a usual ask, as measured with the twenty ideas and twenty changes of the format's <c>eval/</c>. Code and text are about
    /// 3.4 characters a token.
    /// </summary>
    private const decimal Characters = 3.4m;
    private const int PlanWrites = 900, MakeWrites = 11_000, ChangeWrites = 1_100, RepairWrites = 1_400, PickWrites = 300;
    private const decimal MakeRepairs = 0.6m, ChangeRepairs = 0.15m;

    /// <summary>Characters of a first version, which a repair of it reads.</summary>
    private const int MadeFiles = 24_000;

    public decimal Usd(long units) => units * (limits.Value.TokenPricePerMillionUsd ?? 0) / 1_000_000;

    /// <param name="project">Null: there is nothing but an idea.</param>
    public IReadOnlyList<AskPrice> Of(AskKind kind, AskProject? project = null) => [.. models.Offered.Select(model => Of(kind, project, model))];

    private AskPrice Of(AskKind kind, AskProject? project, AiModel model)
    {
        var all = project?.Open.Sum(file => (long)file.Value.Length) ?? 0;
        var picks = kind == AskKind.Change && all > AskPrompts.ReadsAll;
        var read = kind == AskKind.Plan ? project?.Texts.GetValueOrDefault(AskProject.Plan)?.Length ?? 0 : Math.Min(all, AskPrompts.ReadsPicked);
        var empty = new AskPrompts.Parts();
        AiRequest Repair() => AskPrompts.Change(model, empty, repair: true);
        var (first, writes, repairs, repaired) = kind switch
        {
            AskKind.Plan => (AskPrompts.Plan(model, empty), PlanWrites, 0m, 0L),
            AskKind.Make => (AskPrompts.Make(model, empty), MakeWrites, MakeRepairs, read + MadeFiles),
            _ => (AskPrompts.Change(model, empty, repair: false), ChangeWrites, project?.Built == true ? 0 : ChangeRepairs, read)
        };

        var about = Tokens(first, read, writes) + repairs * Tokens(Repair(), repaired, RepairWrites);
        // As they are held: a try that didn't fit costs nothing. A repair can read all that the first answer wrote.
        var most = Held(first, read);
        if (repairs > 0) most += AskRun.MostRepairs * Held(Repair(), Math.Min(repaired + (kind == AskKind.Make ? 3L * AskPrompts.MakeOutput : 0), WorkDrafts.MaxBytes));
        if (picks)
        {
            about += Tokens(AskPrompts.Pick(model, empty), 4_000, PickWrites);
            most += Held(AskPrompts.Pick(model, empty), 200L * WorkDrafts.MaxFiles);
        }
        return new(model.Id, Usd((long)about), Usd(most));

        decimal Tokens(AiRequest request, long characters, int output) =>
            (request.Instruction.Length + characters) / Characters * model.UsageMultiplier + output * model.OutputMultiplier;
        long Held(AiRequest request, long characters) =>
            model.Reserve(AskPrompts.Input(request) + AskPrompts.AsideTokens + 3 * characters / 2, request.MaxOutput);
    }
}
