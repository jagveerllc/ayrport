using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Format;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Infrastructure.Works;

/// <summary>A project's files as the parts of an <c>.ayr</c> file.</summary>
public static class ProjectParts
{
    /// <param name="stored">The parts that aren't text, by their name and SHA-256.</param>
    public static List<AyrPart> Of(JsonElement project, Func<string, string, AyrPart> stored) =>
        [.. WorkProject.Files(project).Select(one => one.File.TryGetProperty("text", out var text)
            ? AyrPart.Of(one.Path, Encoding.UTF8.GetBytes(text.GetString()!))
            : stored(one.Path, one.File.GetProperty("sha256").GetString()!))];

    /// <summary>What is wrong with a project, for the person who writes it.</summary>
    public static RuleException Refusal(AyrException error) => new(400, error.Where is { } place
        ? $"{error.Message} It is about “{PackagePath.Shown(place)}” ({error.Rule})." : $"{error.Message} ({error.Rule})");

    /// <summary>What a work meets while it plays. Everything else in its list is for people who choose one.</summary>
    private static readonly string[] Plays = ["format", "entry", "display", "requires", "uses", "boards", "achievements", "files", "source"];

    /// <summary>
    /// Lets somebody play what has no title, no cover and no maker yet, or a license that is half written. A version needs all of it,
    /// as the packer says.
    /// </summary>
    public static void LeaveOutWords(List<AyrPart> parts, string contents, Guid id) => Change(parts, contents, list =>
    {
        foreach (var name in list.Select(member => member.Key).Where(name => !Plays.Contains(name) && !name.Contains(':')).ToList())
            list.Remove(name);
        foreach (var file in (list["files"] as JsonArray ?? []).OfType<JsonObject>())
            foreach (var name in file.Select(member => member.Key).Where(name => name is not ("path" or "type")).ToList())
                file.Remove(name);
        Complete(list, parts, id);
    });

    /// <summary>What only the maker says, and may not have finished.</summary>
    private static readonly string[] Makers = ["copyright", "license", "date", "changes", "homepage", "basedOn"];
    private static readonly string[] MakersOfFile = ["creators", "copyright", "license", "origin"];

    /// <summary>For the check of what somebody else wrote into a project: only what the maker hasn't said yet is left out or filled in.</summary>
    public static void LeaveOutMakers(List<AyrPart> parts, string contents, Guid id) => Change(parts, contents, list =>
    {
        foreach (var name in Makers) list.Remove(name);
        foreach (var file in (list["files"] as JsonArray ?? []).OfType<JsonObject>())
            foreach (var name in MakersOfFile) file.Remove(name);
        var said = new[] { "title", "description", "language", "cover" }.Where(name => list[name] is { } value && !Blank(value))
            .ToDictionary(name => name, name => list[name]!.DeepClone());
        Complete(list, parts, id);
        foreach (var (name, value) in said) list[name] = value;

        static bool Blank(JsonNode value) => value is JsonValue text && text.TryGetValue<string>(out var words) && string.IsNullOrWhiteSpace(words);
    });

    private static void Complete(JsonObject list, List<AyrPart> parts, Guid id)
    {
        list["id"] = id.ToString("D");
        list["version"] = "0.0.0";
        list["title"] = "A test";
        list["description"] = "A test";
        list["language"] = "zxx";
        list["creators"] = new JsonArray(new JsonObject { ["name"] = "A test" });
        var cover = PlainCover.Name;
        while (parts.Any(part => part.Name.Equals(cover, StringComparison.OrdinalIgnoreCase))) cover = "a-" + cover;
        list["cover"] = new JsonObject { ["file"] = cover, ["alt"] = "A plain color." };
        parts.Add(AyrPart.Of(cover, PlainCover.Draw(null)));
    }

    private static void Change(List<AyrPart> parts, string contents, Action<JsonObject> change)
    {
        try
        {
            // What is wrong with it, the check says.
            if (JsonNode.Parse(contents) is not JsonObject list) return;
            change(list);
            parts[parts.FindIndex(part => part.Name == WorkProject.Contents)] =
                AyrPart.Of(WorkProject.Contents, Encoding.UTF8.GetBytes(list.ToJsonString()));
        }
        catch (Exception error) when (error is JsonException or ArgumentException) { }
    }
}
