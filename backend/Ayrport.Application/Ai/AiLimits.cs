using Microsoft.Extensions.Options;

namespace Ayrport.Application.Ai;

/// <summary><c>Ai</c>, next to the shared settings of the model: how much Ayrport asks of it.</summary>
public sealed class AiLimits
{
    /// <summary>
    /// What a workspace may ask in a day (UTC), also what ends without an answer and costs it nothing. 0: as often as its usage
    /// lasts.
    /// </summary>
    public int MaxModelCallsPerWorkspacePerDay { get; set; } = 500;
}

public sealed class AiLimitsValidator : IValidateOptions<AiLimits>
{
    public ValidateOptionsResult Validate(string? name, AiLimits options) =>
        options.MaxModelCallsPerWorkspacePerDay is >= 0 and <= 1_000_000
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail("Ai:MaxModelCallsPerWorkspacePerDay must be 0 to 1,000,000.");
}
