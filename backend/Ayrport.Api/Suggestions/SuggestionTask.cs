using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Jagveer.Platform.Runtime.Ai;

namespace Ayrport.Api.Suggestions;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SuggestionRequest(Guid RequestId, string Kind, string Action, string Brief,
    [property: JsonRequired] Guid? Revision, [property: JsonRequired] Guid? ReleaseId, string ReleaseRevision,
    string? SceneId = null, int? Start = null, int? End = null, string? Notice = null,
    string? LevelId = null, GameSetting[]? Settings = null, LayoutBox[]? Boxes = null, ScoreSelection? Score = null);

/// <summary>Shared admission ceiling and safety boundary. Tasks supply a closed output schema and validator.</summary>
internal abstract record SuggestionTask(SuggestionRequest Input, AiRequest Question)
{
    public const int Maximum = 32768;
    protected const int Passage = 16384;
    private const int Output = 2048;

    public abstract object? Validate(JsonElement answer);

    public static string[] Allowed(string kind) => kind switch
    {
        PublicationKinds.Game => ["starter", "tune", "layout"],
        PublicationKinds.Track => ["layout", "notes"],
        PublicationKinds.Image => ["layout"],
        PublicationKinds.Story => [.. WritingTask.Actions(kind), "layout"],
        _ => WritingTask.Actions(kind)
    };

    public static SuggestionTask? Create(SuggestionRequest request, JsonElement content)
    {
        if (request.Action == "notes") return NoteTask.Prepare(request);
        if (request.Score != null) return null;
        if (request.Action == "layout") return LayoutTask.Prepare(request);
        if (request.Boxes != null) return null;
        return request.Kind == PublicationKinds.Game ? GameTask.Prepare(request, content) : WritingTask.Prepare(request, content);
    }

    protected static bool Valid(SuggestionRequest request) =>
        request.RequestId != Guid.Empty && Allowed(request.Kind).Contains(request.Action) &&
        request.Brief is { Length: <= 2000 } && Safe(request.Brief);

    protected static JsonElement Field(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    protected static string? Read(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    protected internal static bool Safe(string text) =>
        PlainText.Fits(text, Passage) && Encoding.UTF8.GetByteCount(text) <= Passage &&
        text.IndexOfAny(['<', '>', '\u202d', '\u202e']) < 0 &&
        !Regex.IsMatch(text, @"https?://|javascript:|data:|\]\(|```|\b(?:pornography|pornographic|explicit sex|gore|impersonate)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    protected static AiRequest? Ask(string instructions, string prompt, string name, JsonElement schema)
    {
        // One token per UTF-8 byte plus a margin for provider framing. MaxOutput includes thinking.
        if (Encoding.UTF8.GetByteCount(prompt + instructions + schema.GetRawText()) + 2048 + Output > Maximum)
            return null;
        return new AiRequest(instructions, prompt, name, schema, Output)
            { Repair = false, Patience = TimeSpan.FromSeconds(30) };
    }
}
