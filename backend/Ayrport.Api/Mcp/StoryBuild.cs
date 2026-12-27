using System.ComponentModel;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using ModelContextProtocol;

namespace Ayrport.Api.Mcp;

public sealed record StoryChoice(
    [property: Description("What the reader picks, up to 100 characters")] string Label,
    [property: Description("The id of the scene it leads to")] string Next);

public sealed record StoryScene(
    [property: Description("Up to 100 characters")] string Title,
    [property: Description("Plain text, with an empty line between paragraphs: up to 50 of up to 4,000 characters")] string Text,
    [property: Description("Lowercase letters, numbers and single hyphens. Needed where a choice or next leads here.")] string? Id = null,
    [property: Description("Two to eight choices")] StoryChoice[]? Choices = null,
    [property: Description("The id of the scene that follows, when it isn't the next one in the list")] string? Next = null,
    [property: Description("A complete SVG drawing for the scene, with its xmlns")] string? Svg = null,
    [property: Description("Describes the drawing for people who can't see it")] string? AltText = null);

/// <summary>
/// Turns the scenes that an assistant wrote into the web build that the story editor and the Story tools make:
/// <c>test/fixtures/story-package.json</c> has a story and the files all three must make of it. The processor checks it like
/// any other upload.
/// </summary>
internal static partial class StoryBuild
{
    internal const int MaxBytes = 2 * 1024 * 1024;

    /// <summary>The reader, its fonts and the page, from the download that the Studio offers.</summary>
    private static readonly Lazy<Dictionary<string, byte[]>> Kit = new(() =>
    {
        using var stream = typeof(StoryBuild).Assembly.GetManifestResourceStream("ayrport-stories.zip")!;
        using var zip = new ZipArchive(stream);
        return zip.Entries.ToDictionary(entry => entry.FullName, entry =>
        {
            using var content = new MemoryStream();
            using var file = entry.Open();
            file.CopyTo(content);
            return content.ToArray();
        });
    });

    // The page has the story in a script element of type application/json, where only "<" matters.
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [GeneratedRegex(@"\A[a-z0-9]+(-[a-z0-9]+)*\z")]
    private static partial Regex Slug();

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex EmptyLine();

    [GeneratedRegex(@"\A(LICENSE|NOTICE|ayrport\.v2\.js|bridge/bridge\.js|reader/(reader\.(js|css)|fonts/.+))\z")]
    private static partial Regex Reader();

    [GeneratedRegex(@"\Asdk/(stories/|javascript/)?")]
    private static partial Regex Folder();

    [GeneratedRegex(@"\$([a-z]+)")]
    private static partial Regex Placeholder();

    /// <summary>The build, and how many minutes the story takes to read.</summary>
    /// <exception cref="McpException">What to change in the scenes.</exception>
    internal static (MemoryStream Zip, int Minutes) Write(string title, string language, StoryScene[] scenes)
    {
        var (story, drawings, minutes) = Compose(title, language, scenes);
        return (Pack(story, drawings), minutes);
    }

    /// <summary>
    /// The scenes that <see cref="Write"/> makes the same <c>story.json</c> of; null when it has more than they can say, such as
    /// narration, or came from somewhere else.
    /// </summary>
    internal static StoryScene[]? Read(byte[] data, IReadOnlyDictionary<string, string> drawings)
    {
        try
        {
            if (JsonNode.Parse(data) is not JsonObject story || story["scenes"] is not JsonArray items) return null;
            var ids = items.Select(item => (string?)item!["id"]).ToArray();
            var interactive = items.Any(item => item!["choices"] is JsonArray);
            StoryScene[] scenes = [.. items.Select((item, i) => new StoryScene((string?)item!["title"] ?? "",
                string.Join("\n\n", item["text"]!.AsArray().Select(paragraph => (string?)paragraph)), ids[i],
                item["choices"] is not JsonArray choices ? null
                    : [.. choices.Select(choice => new StoryChoice((string?)choice!["label"] ?? "", (string?)choice["next"] ?? ""))],
                (string?)item["next"] is { } next && (interactive || next != ids.ElementAtOrDefault(i + 1)) ? next : null,
                (string?)item["image"] is { } image ? drawings.GetValueOrDefault(image) : null,
                item["image"] is null ? null : (string?)item["description"]))];
            return JsonNode.DeepEquals(Compose((string?)story["title"] ?? "", (string?)story["language"] ?? "", scenes).Story, story)
                ? scenes : null;
        }
        // Anyone can write a file with this name, so any shape is possible.
        catch (Exception error) when (error is JsonException or InvalidOperationException or NullReferenceException or ArgumentException or McpException)
        {
            return null;
        }
    }

    private static (JsonObject Story, Dictionary<string, byte[]> Drawings, int Minutes) Compose(string title, string language, StoryScene[] scenes)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > 100) throw new McpException("Give the story a title of up to 100 characters.");
        if (scenes.Length is 0 or > 300) throw new McpException("Write between 1 and 300 scenes.");
        var ids = scenes.Select((scene, i) => scene.Id ?? $"scene-{i + 1}").ToArray();
        if (ids.FirstOrDefault(id => id.Length > 64 || !Slug().IsMatch(id)) is { } odd)
            throw new McpException($"The scene id {odd} needs lowercase letters, numbers and single hyphens, up to 64.");
        if (ids.Distinct().Count() < ids.Length) throw new McpException("Give each scene an id of its own.");

        var interactive = scenes.Any(scene => scene.Choices is { Length: > 0 });
        var files = new Dictionary<string, byte[]>();
        var seconds = 0;
        var written = new JsonArray();
        for (var i = 0; i < scenes.Length; i++)
        {
            var scene = scenes[i];
            var problem = (string text) => new McpException($"Scene {ids[i]}: {text}");
            string[] text = [.. EmptyLine().Split((scene.Text ?? "").ReplaceLineEndings("\n")).Select(p => p.Trim()).Where(p => p.Length > 0)];
            if (string.IsNullOrWhiteSpace(scene.Title) || scene.Title.Trim().Length > 100 || scene.Title.Any(char.IsControl))
                throw problem("give it a title of up to 100 characters.");
            if (text.Length is 0 or > 50 || text.Any(p => p.Length > 4000))
                throw problem("write 1 to 50 paragraphs of up to 4,000 characters, with an empty line between them.");
            // Three words a second, and time for the picture, as in the story editor.
            var duration = Math.Min(3600, text.Sum(p => p.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length) / 3 + 5);
            seconds += duration;
            var item = new JsonObject
            {
                ["id"] = ids[i], ["title"] = scene.Title.Trim(), ["description"] = scene.Title.Trim(), ["durationSeconds"] = duration,
                ["text"] = new JsonArray([.. text.Select(p => JsonValue.Create(p))]),
                ["paragraphIds"] = new JsonArray([.. text.Select((_, n) => JsonValue.Create($"p-{n + 1}"))])
            };
            if (scene.Svg is { Length: > 0 } svg)
            {
                if (string.IsNullOrWhiteSpace(scene.AltText) || scene.AltText.Length > 4000)
                    throw problem("describe its drawing in altText.");
                if (!IsSvg(svg)) throw problem("""its drawing isn't a complete SVG. Start with <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1200 800">.""");
                files[$"art/{ids[i]}.svg"] = Encoding.UTF8.GetBytes(svg);
                item["description"] = scene.AltText.Trim();
                item["image"] = $"art/{ids[i]}.svg";
                item["motion"] = "drift";
            }
            if (scene.Choices is { Length: > 0 } choices)
            {
                if (scene.Next is not null) throw problem("give it choices or next, not both.");
                if (choices.Length is 1 or > 8 || choices.Any(c => string.IsNullOrWhiteSpace(c.Label) || c.Label.Trim().Length > 100))
                    throw problem("offer between two and eight choices, each with a label of up to 100 characters.");
                item["choices"] = new JsonArray([.. choices.Select((choice, n) => new JsonObject
                {
                    ["id"] = $"choice-{i + 1}-{n + 1}", ["label"] = choice.Label.Trim(), ["next"] = choice.Next
                })]);
            }
            else if ((scene.Next ?? (interactive ? null : ids.ElementAtOrDefault(i + 1))) is { } next) item["next"] = next;
            written.Add(item);
        }
        CheckWays(ids, written);
        return (new JsonObject
        {
            ["formatVersion"] = 1, ["format"] = interactive ? "interactive-fiction" : "illustrated-story", ["id"] = "story",
            ["title"] = title.Trim(), ["language"] = language, ["start"] = ids[0], ["scenes"] = written
        }, files, Math.Clamp((int)Math.Ceiling(seconds / 60.0), 1, 1440));
    }

    /// <summary>Every scene can be reached, and no way leads back: with one start, a story without circles is all reachable.</summary>
    private static void CheckWays(string[] ids, JsonArray scenes)
    {
        var ways = scenes.ToDictionary(scene => (string)scene!["id"]!, scene => scene!["choices"] is JsonArray choices
            ? choices.Select(choice => (string?)choice!["next"] ?? "").ToArray() : scene["next"] is { } next ? [(string)next!] : []);
        foreach (var (id, targets) in ways)
            if (targets.FirstOrDefault(target => !ways.ContainsKey(target)) is { } unknown)
                throw new McpException($"Scene {id} leads to {unknown}, which isn't the id of a scene.");
        var waiting = ids.ToDictionary(id => id, id => ways.Values.Sum(targets => targets.Count(target => target == id)));
        if (ids.Skip(1).FirstOrDefault(id => waiting[id] == 0) is { } lost)
            throw new McpException($"Nothing leads to scene {lost}. Let a choice or next lead there, or leave it out.");
        var ready = new Queue<string>(ids.Where(id => waiting[id] == 0));
        var done = 0;
        for (; ready.TryDequeue(out var id); done++)
            foreach (var target in ways[id])
                if (--waiting[target] == 0) ready.Enqueue(target);
        if (done < ids.Length)
            throw new McpException($"A story only moves forward, and scene {ids.First(id => waiting[id] > 0)} leads back to itself. " +
                "Write another scene instead.");
    }

    private static bool IsSvg(string svg)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(svg), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 512 * 1024
            });
            if (reader.MoveToContent() != XmlNodeType.Element || reader is not { LocalName: "svg", NamespaceURI: "http://www.w3.org/2000/svg" })
                return false;
            while (reader.Read()) { }
            return true;
        }
        catch (XmlException) { return false; }
    }

    /// <summary>The files of a <c>story.json</c> with its pictures and sounds.</summary>
    internal static MemoryStream Pack(JsonObject story, IReadOnlyDictionary<string, byte[]> assets)
    {
        var data = story.ToJsonString(Json);
        var build = new Dictionary<string, byte[]>(assets)
        {
            ["story.json"] = Encoding.UTF8.GetBytes(data), ["ayrport-game.json"] = Encoding.UTF8.GetBytes(Manifest(story).ToJsonString(Json))
        };
        var narrated = story["scenes"]!.AsArray().Any(scene => scene!["audio"] is not null);
        foreach (var (name, content) in Kit.Value)
        {
            var path = Folder().Replace(name, "");
            if (Reader().IsMatch(path) || narrated && path == "reader/narration.js") build[path] = content;
        }
        string Escape(string key) => ((string)story[key]!).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
            .Replace("\"", "&quot;").Replace("'", "&#x27;");
        string Tags(string tag, params string[] paths) =>
            string.Join("\n  ", paths.Where(build.ContainsKey).Select(path => tag.Replace("*", path)));
        build["index.html"] = Encoding.UTF8.GetBytes(Placeholder().Replace(Encoding.UTF8.GetString(Kit.Value["sdk/stories/index.html"]),
            place => place.Groups[1].Value switch
            {
                "title" or "language" => Escape(place.Groups[1].Value),
                "styles" => Tags("""<link rel="stylesheet" href="*">""", "reader/reader.css"),
                "scripts" => Tags("""<script src="*"></script>""", "ayrport.v2.js", "bridge/bridge.js", "reader/narration.js", "reader/reader.js"),
                "data" => data.Replace("<", "\\u003c"),
                _ => ""
            }));
        if (assets.Values.Sum(file => (long)file.Length) + data.Length > MaxBytes)
            throw new McpException("The story is larger than 2 MiB. Use smaller drawings.");

        var result = new MemoryStream();
        using (var archive = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, content) in build)
            {
                using var stream = archive.CreateEntry(path, CompressionLevel.Fastest).Open();
                stream.Write(content);
            }
        result.Position = 0;
        return result;
    }

    private static JsonObject Manifest(JsonObject story)
    {
        var excerpts = (story["excerpts"]?.DeepClone() as JsonArray) ?? [];
        foreach (var excerpt in excerpts) excerpt!.AsObject().Remove("scenes");
        var routes = excerpts.Select(excerpt => (string)excerpt!["routeId"]!).Prepend((string)story["start"]!).Distinct();
        return new JsonObject
        {
            ["schemaVersion"] = 2, ["runtime"] = "web", ["entrypoint"] = "index.html", ["engine"] = "ayrport-stories",
            ["story"] = new JsonObject
            {
                ["version"] = 1, ["routes"] = new JsonArray([.. routes.Select(route => JsonValue.Create(route))]), ["excerpts"] = excerpts
            }
        };
    }
}
