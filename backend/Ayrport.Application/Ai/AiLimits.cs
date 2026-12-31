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

    public AiPictures Pictures { get; set; } = new();

    public AiVoice Voice { get; set; } = new();
}

/// <summary>
/// <c>Ai:Pictures</c>: Google's model that draws. The multipliers say how many <c>ai_tokens</c> each of its tokens is. Without them they are
/// Google's prices for Gemini Nano Banana 3, next to a token that Gemini Helium reads.
/// </summary>
public sealed class AiPictures
{
    /// <summary>Empty: nobody can have a picture drawn.</summary>
    public string? Model { get; set; }

    public decimal InputMultiplier { get; set; } = 1;

    /// <summary>What it thinks and writes.</summary>
    public decimal OutputMultiplier { get; set; } = 5;

    public decimal PictureMultiplier { get; set; } = 20;
}

/// <summary><c>Ai:Voice</c>: Google's model that reads aloud. Without multipliers they are the prices for Gemini 3.8 Flash TTS.</summary>
public sealed class AiVoice
{
    /// <summary>Empty: nobody can have a text read.</summary>
    public string? Model { get; set; }

    public decimal InputMultiplier { get; set; } = 0.67m;

    public decimal SoundMultiplier { get; set; } = 12;
}

public sealed class AiLimitsValidator(IOptions<AiOptions> ai) : IValidateOptions<AiLimits>
{
    public ValidateOptionsResult Validate(string? name, AiLimits options)
    {
        if (options.MaxModelCallsPerWorkspacePerDay is not (>= 0 and <= 1_000_000))
            return ValidateOptionsResult.Fail("Ai:MaxModelCallsPerWorkspacePerDay must be 0 to 1,000,000.");
        if (ai.Value.Enabled && options.TokenPricePerMillionUsd is not (>= 0 and <= 10_000))
            return ValidateOptionsResult.Fail("Ai:TokenPricePerMillionUsd is needed with an Ai:Provider, because people see what a request costs before they send it: the price of a million ai_tokens in your catalog, 0 to 10,000.");
        var (pictures, voice) = (options.Pictures, options.Voice);
        foreach (var (section, model, multipliers) in new[]
                 {
                     ("Ai:Pictures", pictures.Model, new[] { pictures.InputMultiplier, pictures.OutputMultiplier, pictures.PictureMultiplier }),
                     ("Ai:Voice", voice.Model, [voice.InputMultiplier, voice.SoundMultiplier])
                 })
        {
            if (string.IsNullOrWhiteSpace(model)) continue;
            // With no provider at all it is off, as the rest of AI is.
            if (ai.Value.Provider is AiProvider.OpenAI or AiProvider.Anthropic)
                return ValidateOptionsResult.Fail($"{section}:Model is a model of Google, so Ai:Provider must be gemini or vertex.");
            if (model.Length > 200 || !model.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '.' or '_' or '-'))
                return ValidateOptionsResult.Fail($"{section}:Model must be a model ID.");
            if (multipliers.Any(multiplier => multiplier is not (> 0 and <= 1000)))
                return ValidateOptionsResult.Fail($"{section} has a multiplier that isn't above 0 and at most 1000.");
        }
        return ValidateOptionsResult.Success;
    }
}
