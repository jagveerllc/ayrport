using Jagveer.Platform.Runtime.Ai;
using Microsoft.Extensions.Options;

namespace Ayrport.Application.Ai;

/// <summary><c>Ai</c>, next to the shared settings of the model: how much Ayrport asks of it, and what people read about its price.</summary>
public sealed class AiLimits
{
    /// <summary>
    /// What a workspace may ask in a day (UTC), also what ends without an answer and costs it nothing. 0: as often as its usage
    /// lasts.
    /// </summary>
    public int MaxModelCallsPerWorkspacePerDay { get; set; } = 500;

    /// <summary>
    /// What a million <c>ai_tokens</c> cost in the catalog of Accounts, in US dollars. Studio says with it what a request will cost, before
    /// somebody sends it.
    /// </summary>
    public decimal? TokenPricePerMillionUsd { get; set; }
}

public sealed class AiLimitsValidator(IOptions<AiOptions> ai) : IValidateOptions<AiLimits>
{
    public ValidateOptionsResult Validate(string? name, AiLimits options) =>
        options.MaxModelCallsPerWorkspacePerDay is not (>= 0 and <= 1_000_000)
            ? ValidateOptionsResult.Fail("Ai:MaxModelCallsPerWorkspacePerDay must be 0 to 1,000,000.")
        : ai.Value.Enabled && options.TokenPricePerMillionUsd is not (>= 0 and <= 10_000)
            ? ValidateOptionsResult.Fail("Ai:TokenPricePerMillionUsd is needed with an Ai:Provider, because people see what a request costs before they send it: the price of a million ai_tokens in your catalog, 0 to 10,000.")
        : ValidateOptionsResult.Success;
}
