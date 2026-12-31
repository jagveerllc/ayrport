using Jagveer.Platform.Runtime.Ai;

namespace Ayrport.Tests.TestSupport;

/// <summary>The AI model as a test answers it. It keeps what it was asked.</summary>
internal sealed class ScriptedAi(Func<AiRequest, AiAnswer> reply) : IAiClient
{
    /// <summary>Settings with which AI is on. Nothing answers at the address.</summary>
    public static readonly IReadOnlyDictionary<string, string?> Settings = new Dictionary<string, string?>
    {
        ["Ai:Provider"] = "openai", ["Ai:BaseUrl"] = "https://ai.example.test/v1", ["Ai:Model"] = "plain",
        ["Ai:Models:0:Id"] = "large", ["Ai:Models:0:UsageMultiplier"] = "3",
        ["Ai:TokenPricePerMillionUsd"] = "2"
    };

    public Func<AiRequest, AiAnswer> Reply { get; set; } = reply;

    public List<AiRequest> Requests { get; } = [];

    public Task<AiAnswer> AskAsync(AiRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        // As the shared part does: what a test's model throws is what the request ends with.
        return Task.Run(() => Reply(request), CancellationToken.None);
    }
}
