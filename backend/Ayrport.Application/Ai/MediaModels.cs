using System.Text.Json;
using Jagveer.Platform.Runtime.Ai;
using Microsoft.Extensions.Options;

namespace Ayrport.Application.Ai;

/// <summary>A picture for a model to look at.</summary>
public sealed record PictureInput(string Type, byte[] Content);

/// <param name="Prompt">What the picture shows, from a person. So are the <paramref name="Pictures"/>, which come before it.</param>
/// <param name="Ratio">Such as <c>16:9</c>. Null: as the first of the pictures.</param>
/// <param name="Clear">Without a background, which only a PNG can have.</param>
/// <param name="Type">What it should be. The model may still answer with a PNG.</param>
public sealed record PictureOrder(string Instruction, string Prompt, IReadOnlyList<PictureInput> Pictures, string? Ratio, bool Clear, string Type);

/// <summary>A file that a model made, as it came, and the units that it is worth.</summary>
public sealed record MadeMedia(string Type, byte[] Content, long Units);

/// <summary>Which models of Google draw and read aloud, and how many units of <see cref="AiRequests.Meter"/> they take.</summary>
public sealed class MediaRates(AiModels models, IOptions<AiLimits> limits)
{
    /// <summary>The most that a model that draws may think and write in all. The picture is a part of it, and always as long.</summary>
    internal const int DrawOutput = 4096, PictureTokens = 1120;

    /// <summary>The most that is said about a picture.</summary>
    internal const int LookOutput = 1024;

    /// <summary>A second of speech has 25 tokens. An answer never has more than this.</summary>
    private const int MostSound = 16_384;

    private readonly AiPictures pictures = limits.Value.Pictures;
    private readonly AiVoice voice = limits.Value.Voice;

    /// <summary>The model that draws. Null: none does.</summary>
    public string? Draws => models.Enabled && !string.IsNullOrWhiteSpace(pictures.Model) ? pictures.Model : null;

    /// <summary>The model that reads aloud. Null: none does.</summary>
    public string? Speaks => models.Enabled && !string.IsNullOrWhiteSpace(voice.Model) ? voice.Model : null;

    /// <param name="input">Tokens of the words.</param>
    /// <param name="seen">How many pictures it looks at first.</param>
    /// <param name="thinks">Tokens. Null: as many as it may.</param>
    public long Draw(long input, int seen, int? thinks = null) =>
        Drawn(input + (long)seen * PictureTokens, PictureTokens, thinks ?? DrawOutput - PictureTokens);

    /// <summary>What the default model takes to say what is in a picture.</summary>
    /// <param name="seen">How many pictures it looks at.</param>
    public long Look(long input, int seen = 1, int? writes = null) => models.Default.Reserve(input + (long)seen * PictureTokens, writes ?? LookOutput);

    public long Speak(long input, long seconds) => Spoken(input, Math.Min(seconds * 25, MostSound));

    internal long Drawn(long input, long picture, long written) =>
        Whole(input * pictures.InputMultiplier + picture * pictures.PictureMultiplier + written * pictures.OutputMultiplier);

    internal long Spoken(long input, long sound) => Whole(input * voice.InputMultiplier + sound * voice.SoundMultiplier);

    private static long Whole(decimal units) => (long)Math.Ceiling(units);
}

/// <summary>
/// The models of Google that draw, look at pictures and read aloud. Their answers aren't text, so the shared client can't ask them. Each of
/// them refuses by itself what its own rules forbid, and the caller has its own on top.
/// </summary>
public sealed class MediaModels(AiConnection connection, AiModels models, MediaRates rates)
{
    /// <summary>A PNG of a drawing with much in it has 10 MB as an answer, because the model signs it with twice its length.</summary>
    public const int MaxAnswerBytes = 24 * 1024 * 1024;

    private static readonly object[] Safety =
    [
        .. new[] { "HARM_CATEGORY_HARASSMENT", "HARM_CATEGORY_HATE_SPEECH", "HARM_CATEGORY_SEXUALLY_EXPLICIT", "HARM_CATEGORY_DANGEROUS_CONTENT" }
            .Select(category => new { category, threshold = "BLOCK_MEDIUM_AND_ABOVE" })
    ];

    public async Task<MadeMedia> DrawAsync(PictureOrder order)
    {
        // Gemini's own API doesn't know these two, and then answers with what it likes.
        var vertex = connection.Provider == AiProvider.Vertex;
        var answer = await SendAsync(rates.Draws!, new
        {
            systemInstruction = new { parts = new[] { new { text = order.Instruction } } },
            contents = new[] { new { role = "user", parts = (object[])[.. order.Pictures.Select(Inline), new { text = order.Prompt }] } },
            safetySettings = Safety,
            generationConfig = new
            {
                responseModalities = new[] { "IMAGE" },
                maxOutputTokens = MediaRates.DrawOutput,
                thinkingConfig = new { thinkingLevel = "MINIMAL" },
                imageConfig = new
                {
                    aspectRatio = order.Ratio, imageSize = "1K", background = order.Clear ? "TRANSPARENT" : null,
                    prominentPeople = vertex ? "BLOCK_PROMINENT_PEOPLE" : null,
                    imageOutputOptions = vertex ? new { mimeType = order.Clear ? "image/png" : order.Type } : null
                }
            }
        }, TimeSpan.FromMinutes(2));
        var (type, content) = Media(answer, "image/");
        var usage = AiUsage.Read(connection.Provider, answer);
        // Everything counts as part of the picture that the provider doesn't call something else.
        var drawn = usage is null ? 0 : Math.Min(Details(answer, "IMAGE") ?? usage.Output, usage.Output);
        return new(type, content, usage is null ? rates.Draw(0, order.Pictures.Count) : rates.Drawn(usage.Input, drawn, usage.Output - drawn));
    }

    /// <summary>What the default model says about pictures, in the form of <paramref name="schema"/>.</summary>
    public async Task<(JsonElement Json, long Units)> LookAsync(string instruction, string prompt, IReadOnlyList<PictureInput> pictures, object schema)
    {
        var answer = await SendAsync(models.Default.Id, new
        {
            systemInstruction = new { parts = new[] { new { text = instruction } } },
            contents = new[] { new { role = "user", parts = (object[])[.. pictures.Select(Inline), new { text = prompt }] } },
            generationConfig = new
            {
                responseMimeType = "application/json", responseJsonSchema = schema, maxOutputTokens = MediaRates.LookOutput, thinkingConfig = new { thinkingLevel = "MINIMAL" }
            }
        }, TimeSpan.FromMinutes(1));
        var usage = AiUsage.Read(connection.Provider, answer);
        var text = string.Concat(Parts(answer, usage).Where(part => !Thought(part)).Select(part => part.TryGetProperty("text", out var words) ? words.GetString() : ""));
        try { return (JsonSerializer.Deserialize<JsonElement>(text), models.Default.Weigh(usage) ?? rates.Look(0, pictures.Count)); }
        catch (JsonException error) { throw new AiAnswerException("What the model says about a picture can't be read.", usage, inner: error); }
    }

    /// <param name="name">One of the model's own voices. It never gets a recording of somebody to imitate.</param>
    /// <param name="style">How it speaks, which it doesn't read aloud.</param>
    public async Task<MadeMedia> SpeakAsync(string text, string name, string? style)
    {
        var answer = await SendAsync(rates.Speaks!, new
        {
            contents = new[] { new { role = "user", parts = new[] { new { text, speechMetadata = style is null ? null : new { style } } } } },
            safetySettings = Safety,
            generationConfig = new
            {
                responseModalities = new[] { "AUDIO" },
                speechConfig = new { voiceConfig = new { prebuiltVoiceConfig = new { voiceName = name } } },
                responseFormat = new { audio = new { mimeType = "AUDIO_MP3" } }
            }
        }, TimeSpan.FromMinutes(4));
        var (_, content) = Media(answer, "audio/");
        var usage = AiUsage.Read(connection.Provider, answer);
        return new("audio/mpeg", content, usage is null ? rates.Speak(0, long.MaxValue / 25) : rates.Spoken(usage.Input, usage.Output));
    }

    private async Task<JsonElement> SendAsync(string model, object body, TimeSpan patience)
    {
        using var limit = new CancellationTokenSource(patience);
        return await connection.SendAsync(models.Named(model), body, limit.Token);
    }

    private static object Inline(PictureInput picture) => new { inlineData = new { mimeType = picture.Type, data = Convert.ToBase64String(picture.Content) } };

    private static bool Thought(JsonElement part) => part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True;

    private (string Type, byte[] Content) Media(JsonElement answer, string kind)
    {
        var usage = AiUsage.Read(connection.Provider, answer);
        foreach (var part in Parts(answer, usage))
            if (!Thought(part) && part.TryGetProperty("inlineData", out var data) && data.TryGetProperty("mimeType", out var type) &&
                type.GetString() is { } named && named.StartsWith(kind, StringComparison.Ordinal) && data.GetProperty("data").TryGetBytesFromBase64(out var content))
                return (named.Split(';')[0], content);
        throw new AiAnswerException("The model made nothing.", usage);
    }

    /// <summary>What the model answered with, or why it didn't.</summary>
    private static List<JsonElement> Parts(JsonElement answer, AiUsage? usage)
    {
        try
        {
            var blocked = answer.TryGetProperty("promptFeedback", out var feedback) && feedback.TryGetProperty("blockReason", out var why) ? why.GetString() : null;
            var candidate = answer.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0 ? candidates[0] : default;
            var reason = blocked ?? (candidate.ValueKind == JsonValueKind.Object && candidate.TryGetProperty("finishReason", out var finish) ? finish.GetString() : "nothing");
            // Every other reason but these is one of its rules. It has many names for them, and new ones come.
            if (reason != "STOP") throw new AiAnswerException($"The model stopped with {reason}.", usage, declined: reason is not ("nothing" or "MAX_TOKENS" or "OTHER" or "IMAGE_OTHER"));
            return candidate.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts) ? [.. parts.EnumerateArray()] : [];
        }
        catch (InvalidOperationException error)
        {
            throw new AiAnswerException("The AI provider's answer has another form than its documentation says.", usage, inner: error);
        }
    }

    /// <summary>The tokens of one kind among those that the model wrote. Null: it didn't say.</summary>
    private static long? Details(JsonElement answer, string kind)
    {
        if (!answer.GetProperty("usageMetadata").TryGetProperty("candidatesTokensDetails", out var details) || details.ValueKind != JsonValueKind.Array) return null;
        long sum = 0;
        foreach (var detail in details.EnumerateArray())
            if (detail.TryGetProperty("modality", out var modality) && modality.GetString() == kind && detail.TryGetProperty("tokenCount", out var count)) sum += count.GetInt64();
        return sum;
    }
}
