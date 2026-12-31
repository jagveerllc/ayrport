using System.Text;
using Ayrport.Application.Ai;
using Ayrport.Application.Works;
using Jagveer.Platform.Runtime.Ai;
using Microsoft.Extensions.Options;

namespace Ayrport.Application.Asks;

/// <summary>What an ask costs the workspace, in US dollars.</summary>
/// <param name="About">What one like it usually costs, with the repairs that are usually needed.</param>
/// <param name="Most">It never costs more: with every repair, and each answer as long as it can be.</param>
public sealed record AskPrice(string Model, decimal About, decimal Most);

/// <summary>What it costs to have a text read aloud. It depends on the length, so there is a part for every 1,000 bytes of it in UTF-8.</summary>
public sealed record VoicePrice(string Model, decimal About, decimal AboutEach, decimal Most, decimal MostEach);

/// <summary>What an ask will cost, said before it is sent.</summary>
public sealed class AskPrices(AiModels models, MediaRates rates, IOptions<AiLimits> limits)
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

    /// <summary>What a picture costs, or three in different styles. Null: nothing here draws.</summary>
    public AskPrice? Picture(bool styles) => rates.Draws is not { } model ? null
        : new(model, Usd(AskMedia.UsuallyToDraw(rates, models, styles)), Usd(AskMedia.MostToDraw(rates, models, 4 * AskMedia.MaxText, styles ? 0 : AskMedia.MaxLike + 1, styles)));

    /// <summary>Null: nothing here reads aloud.</summary>
    public VoicePrice? Voice()
    {
        if (rates.Speaks is not { } model) return null;
        // From two lengths, because the parts of a price aren't said twice.
        const int far = 3_000;
        var (about, most) = (AskMedia.UsuallyToSpeak(rates, models, 0), AskMedia.MostToSpeak(rates, models, 0));
        return new(model, Usd(about), Usd(AskMedia.UsuallyToSpeak(rates, models, far) - about) * 1000 / far, Usd(most), Usd(AskMedia.MostToSpeak(rates, models, far) - most) * 1000 / far);
    }

    /// <param name="project">Null: there is nothing but an idea.</param>
    public IReadOnlyList<AskPrice> Of(AskKind kind, AskProject? project = null) => [.. models.Offered.Select(model => Of(kind, project, model))];

    private AskPrice Of(AskKind kind, AskProject? project, AiModel model)
    {
        string?[] texts = kind == AskKind.Plan ? [project?.Texts.GetValueOrDefault(AskProject.Plan)] : [.. project?.Open.Select(file => file.Value) ?? []];
        var (characters, bytes) = (texts.Sum(text => (long)(text?.Length ?? 0)), texts.Sum(text => (long)Encoding.UTF8.GetByteCount(text ?? "")));
        var picks = kind == AskKind.Change && characters > AskPrompts.ReadsAll;
        if (picks) (characters, bytes) = (Math.Min(characters, AskPrompts.ReadsPicked), Math.Min(bytes, 3L * AskPrompts.ReadsPicked));
        var empty = new AskPrompts.Parts();
        AiRequest Repair() => AskPrompts.Change(model, empty, repair: true);
        var (first, writes, repairs, made) = kind switch
        {
            AskKind.Plan => (AskPrompts.Plan(model, empty), PlanWrites, 0m, 0),
            AskKind.Make => (AskPrompts.Make(model, empty), MakeWrites, MakeRepairs, MadeFiles),
            _ => (AskPrompts.Change(model, empty, repair: false), ChangeWrites, project?.Built == true ? 0 : ChangeRepairs, 0)
        };

        var about = Tokens(first, characters, writes) + repairs * Tokens(Repair(), characters + made, RepairWrites);
        var most = Most(first, bytes / 2);
        // A repair reads what the answers before it wrote, which is about as many tokens again.
        for (var repair = 0; repairs > 0 && repair < AskRun.MostRepairs; repair++)
            most += Most(Repair(), bytes / 2 + first.MaxOutput + repair * AskPrompts.RepairOutput);
        if (picks)
        {
            about += Tokens(AskPrompts.Pick(model, empty), 4_000, PickWrites);
            most += Most(AskPrompts.Pick(model, empty), 80L * WorkDrafts.MaxFiles);
        }
        return new(model.Id, Usd((long)about), Usd(most));

        decimal Tokens(AiRequest request, long read, int written) =>
            (request.Instruction.Length + read) / Characters * model.UsageMultiplier + written * model.OutputMultiplier;
        long Most(AiRequest request, long read) => model.Reserve(AskPrompts.Input(request) + AskPrompts.AsideTokens + read, request.MaxOutput);
    }
}
