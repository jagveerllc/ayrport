using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ayrport.Application.Common;
using Ayrport.Application.Works;

namespace Ayrport.Application.Publishing;

/// <summary>Studio starters are buildable game projects or text-only stories and poems.
/// Editor scenes use an empty next for the following scene and "-" for an ending or a decision.</summary>
public static partial class StarterContent
{
    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private sealed record PoemDraft(Poem Edition, JsonElement Pictures);
    private sealed record Poem(string Text);
    private sealed record StoryDraft(Story Story, JsonElement Files);
    private sealed record Story(int FormatVersion, string Id, string Title, string Language,
        Scene[] Scenes, JsonElement Excerpts);
    private sealed record Scene(string Id, string Title, string Text, string Next, Choice[] Choices,
        double DurationSeconds, string Description, string Captions);
    private sealed record Choice(string Id, string Label, string Next);

    public static bool Valid(string kind, JsonElement initial)
    {
        if (initial.ValueKind != JsonValueKind.Object) return false;
        if (kind == PublicationKinds.Game) return GameProject.Buildable(initial) &&
            (!ArtifactProject.IsArtifact(initial) || ArtifactProject.MatchesFiles(initial, []));
        try
        {
            if (kind == PublicationKinds.Poem)
            {
                var poem = initial.Deserialize<PoemDraft>(Strict);
                return poem is not null && Empty(poem.Pictures) &&
                    new EditionInput { Text = poem.Edition.Text }.Validate(kind) is null;
            }
            if (kind != PublicationKinds.Story) return false;
            var draft = initial.Deserialize<StoryDraft>(Strict);
            if (draft is null) return false;
            var story = draft.Story;
            return Empty(draft.Files) && story.FormatVersion == 1 && GameletDeclaration.IsSlug(story.Id) &&
                Title(story.Title) && story.Language.Length <= 35 && Language().IsMatch(story.Language) &&
                story.Excerpts.ValueKind == JsonValueKind.Array && story.Excerpts.GetArrayLength() == 0 &&
                story.Scenes.Length is > 0 and <= 1000 && story.Scenes.All(s => s is not null) && ValidScenes(story.Scenes);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool Empty(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && !value.EnumerateObject().Any();

    private static bool Title(string value) =>
        PlainText.Fits(value, 100, required: true) && !value.Contains('\n') && !value.Contains('\r');

    [GeneratedRegex(@"\A[a-zA-Z]{2,3}(?:-[a-zA-Z0-9]{2,8})*\z", RegexOptions.NonBacktracking)]
    private static partial Regex Language();

    [GeneratedRegex(@"\n\s*\n", RegexOptions.NonBacktracking)]
    private static partial Regex ParagraphBreak();

    private static bool ValidScenes(Scene[] scenes)
    {
        var links = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var choices = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < scenes.Length; i++)
        {
            var scene = scenes[i];
            if (!GameletDeclaration.IsSlug(scene.Id) || !links.TryAdd(scene.Id, []) || !Title(scene.Title) ||
                scene.DurationSeconds is not (> 0 and <= 3600) || scene.Description != "" || scene.Captions != "" ||
                !PlainText.Fits(scene.Text, 50 * 4000 + 49 * 2, required: true)) return false;
            var paragraphs = ParagraphBreak().Split(scene.Text);
            if (paragraphs.Length > 50 || paragraphs.Any(p => p.Trim().Length > 4000)) return false;
            if (scene.Choices.Length == 0)
            {
                if (scene.Next == "-") continue;
                if (scene.Next == "" && i == scenes.Length - 1) return false;
                links[scene.Id].Add(scene.Next == "" ? scenes[i + 1].Id : scene.Next);
                continue;
            }
            if (scene.Next != "-" || scene.Choices.Length is < 2 or > 8) return false;
            foreach (var choice in scene.Choices)
            {
                if (choice is null || !GameletDeclaration.IsSlug(choice.Id) || !choices.Add(choice.Id) ||
                    !Title(choice.Label)) return false;
                links[scene.Id].Add(choice.Next);
            }
        }

        // Walk only from the first scene. Missing destinations, cycles and unreachable scenes all fail.
        var incoming = links.Keys.ToDictionary(id => id, _ => 0);
        foreach (var target in links.Values.SelectMany(next => next))
        {
            if (!incoming.ContainsKey(target)) return false;
            incoming[target]++;
        }
        if (incoming[scenes[0].Id] != 0) return false;
        var order = new List<string> { scenes[0].Id };
        for (var i = 0; i < order.Count; i++)
            foreach (var target in links[order[i]])
                if (--incoming[target] == 0) order.Add(target);
        return order.Count == scenes.Length;
    }
}
