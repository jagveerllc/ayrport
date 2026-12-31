using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Format;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Infrastructure.Works;

/// <summary>A project's files as those of the work that it becomes.</summary>
public static class ProjectParts
{
    /// <param name="id">The one of the title's versions, for a contents list that doesn't name it.</param>
    /// <param name="stored">The parts of a project that aren't text, by their name and SHA-256.</param>
    public static IReadOnlyList<AyrPart> Of(JsonElement project, Guid id, Func<string, string, AyrPart> stored)
    {
        var parts = new List<AyrPart>();
        foreach (var (path, file) in ArtifactOutput.Files(project))
            parts.Add(file.TryGetProperty("text", out var text) ? AyrPart.Of(path, Encoding.UTF8.GetBytes(text.GetString()!))
                : stored(path, file.GetProperty("sha256").GetString()!));
        Complete(parts, project, id);
        return parts;
    }

    /// <summary>What is wrong with a project, for the person who writes it.</summary>
    public static RuleException Refusal(AyrException error) => new(400, error.Where is { } place
        ? $"{error.Message} It is about “{PackagePath.Shown(place)}” ({error.Rule})." : $"{error.Message} ({error.Rule})");

    /// <summary>
    /// What a maker needn't write: which title it is, and a cover, so that they can try and publish it before drawing one.
    /// </summary>
    private static void Complete(List<AyrPart> parts, JsonElement project, Guid id)
    {
        var at = parts.FindIndex(part => part.Name == ArtifactProject.Contents);
        if (at < 0) return;
        var text = ArtifactOutput.Files(project).First(file => file.Path == ArtifactProject.Contents).File.GetProperty("text").GetString()!;
        JsonObject? list;
        var (named, covered) = (false, false);
        // What is wrong with it, the packing says.
        try
        {
            list = JsonNode.Parse(text) as JsonObject;
            (named, covered) = (list?.ContainsKey("id") == true, list?.ContainsKey("cover") == true);
        }
        catch (Exception error) when (error is JsonException or ArgumentException) { return; }
        if (list is null || named && covered) return;
        if (!named) list["id"] = id.ToString("D");
        if (!covered && parts.All(part => part.Name != PlainCover.Name))
        {
            var color = list["color"] is JsonValue value && value.TryGetValue<string>(out var said) ? said : null;
            list["cover"] = new JsonObject { ["file"] = PlainCover.Name, ["alt"] = "A plain color." };
            parts.Add(AyrPart.Of(PlainCover.Name, PlainCover.Draw(color)));
        }
        parts[at] = AyrPart.Of(ArtifactProject.Contents, Encoding.UTF8.GetBytes(list.ToJsonString()));
    }
}
