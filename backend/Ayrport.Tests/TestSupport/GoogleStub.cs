using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Tests.Media;
using Jagveer.Platform.Runtime.Ai;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.TestSupport;

/// <summary>Google's models as a test answers them, in the form that Google documents. It keeps what they were asked.</summary>
internal sealed class GoogleStub : HttpMessageHandler
{
    public const string Draws = "draws", Speaks = "speaks", Writes = "writes";

    /// <summary>Settings with which all three are on.</summary>
    public static readonly IReadOnlyDictionary<string, string?> Settings = new Dictionary<string, string?>
    {
        ["Ai:Provider"] = "gemini", ["Ai:ApiKey"] = "not-used", ["Ai:Model"] = Writes, ["Ai:Models:0:Id"] = Writes, ["Ai:Models:0:OutputMultiplier"] = "5",
        ["Ai:TokenPricePerMillionUsd"] = "2", ["Ai:Pictures:Model"] = Draws, ["Ai:Voice:Model"] = Speaks
    };

    public static readonly byte[] Recording = [.. "ID3"u8, 4, 0, 0, 0, 0, 0, 0, 0xFF, 0xFB, 0x90, 0x44];

    /// <summary>By the model. A picture is a new one each time.</summary>
    public Func<JsonElement, object> Draw { get; set; } = _ => Media("image/jpeg", TestImages.Jpeg(64, 36, new((uint)Random.Shared.Next() | 0xFF000000)), "IMAGE", 1120, thoughts: 400);
    public Func<JsonElement, object> Speak { get; set; } = _ => Media("audio/mp3; rate=44100; channels=1", Recording, "AUDIO", 200, input: 30);

    /// <summary>What the model that writes says about a picture or a text, and three styles.</summary>
    public Func<JsonElement, object> Write { get; set; } = body => Json(Properties(body).Contains("styles")
        ? new { styles = new[] { "Ink", "Gouache", "Paper" }.Select(name => new { name, look = $"{name}, muted colors" }) }
        : new { name = "Fox in Snow!", description = "A fox stands in the snow.", matches = true, suitable = true, why = "" });

    public ConcurrentQueue<(string Model, JsonElement Body)> Requests { get; } = [];

    public void Answer(IServiceCollection services) =>
        services.AddHttpClient(AiSetup.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new Shared(this));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var model = request.RequestUri!.Segments[^1].Split(':')[0];
        var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
        Requests.Enqueue((model, body));
        return new() { Content = JsonContent.Create((model switch { Draws => Draw, Speaks => Speak, _ => Write })(body)) };
    }

    public IReadOnlyList<JsonElement> Asked(string model) => [.. Requests.Where(request => request.Model == model).Select(request => request.Body)];

    /// <summary>The words that a model was asked with.</summary>
    public static string Prompt(JsonElement body) => string.Concat(body.GetProperty("contents")[0].GetProperty("parts").EnumerateArray()
        .Select(part => part.TryGetProperty("text", out var text) ? text.GetString() : ""));

    public static byte[][] Pictures(JsonElement body) => [.. body.GetProperty("contents")[0].GetProperty("parts").EnumerateArray()
        .Where(part => part.TryGetProperty("inlineData", out _)).Select(part => part.GetProperty("inlineData").GetProperty("data").GetBytesFromBase64())];

    private static HashSet<string> Properties(JsonElement body) =>
        [.. body.GetProperty("generationConfig").GetProperty("responseJsonSchema").GetProperty("properties").EnumerateObject().Select(property => property.Name)];

    public static object Json(object answer) => new
    {
        candidates = new[] { new { content = new { role = "model", parts = new[] { new { text = JsonSerializer.Serialize(answer) } } }, finishReason = "STOP" } },
        usageMetadata = new { promptTokenCount = 1000, candidatesTokenCount = 100, totalTokenCount = 1100 }
    };

    /// <param name="signed">How long the model's signature is.</param>
    public static object Media(string type, byte[] content, string modality, int tokens, int input = 100, int thoughts = 0, int signed = 100) => new
    {
        candidates = new[]
        {
            new
            {
                content = new { role = "model", parts = new[] { new { inlineData = new { mimeType = type, data = Convert.ToBase64String(content) }, thoughtSignature = new string('A', signed) } } },
                finishReason = "STOP"
            }
        },
        usageMetadata = new
        {
            promptTokenCount = input, candidatesTokenCount = tokens, thoughtsTokenCount = thoughts, totalTokenCount = input + tokens + thoughts,
            candidatesTokensDetails = new[] { new { modality, tokenCount = tokens } }
        }
    };

    /// <summary>One of its rules is against it. The tokens count, and there is nothing.</summary>
    public static object Refused(string reason) => new
    {
        candidates = new[] { new { content = new { role = "model" }, finishReason = reason } }, usageMetadata = new { promptTokenCount = 100, thoughtsTokenCount = 300, totalTokenCount = 400 }
    };

    /// <summary>The factory of clients throws its handlers away after a while.</summary>
    private sealed class Shared(GoogleStub stub) : DelegatingHandler(stub)
    {
        protected override void Dispose(bool disposing) { }
    }
}
