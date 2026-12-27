using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Api.Mcp;
using ModelContextProtocol;

namespace Ayrport.Tests.Api;

/// <summary>The story editor's and the Story tools' tests read the same file, so all three make the same package.</summary>
public sealed class StoryBuildTests
{
    private const string Drawing = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 9 9"><path d="M0 0h9"/></svg>""";

    private static Dictionary<string, string> Unpack(MemoryStream build)
    {
        using var zip = new ZipArchive(build);
        return zip.Entries.ToDictionary(entry => entry.FullName, entry =>
        {
            using var reader = new StreamReader(entry.Open());
            return reader.ReadToEnd();
        });
    }

    private static JsonNode Story(params StoryScene[] scenes)
    {
        using var build = StoryBuild.Write("The lamp", "en", scenes).Zip;
        return JsonNode.Parse(Unpack(build)["story.json"])!;
    }

    private static string Refusal(params StoryScene[] scenes) =>
        Assert.Throws<McpException>(() => StoryBuild.Write("The lamp", "en", scenes)).Message;

    [Fact]
    public void A_build_is_the_package_that_the_story_tools_make()
    {
        var shared = JsonNode.Parse(File.ReadAllText(Path.Combine(Repository.Root, "test", "fixtures", "story-package.json")))!;
        using var build = StoryBuild.Pack(shared["story"]!.AsObject(), new Dictionary<string, byte[]>
        {
            ["art/door.svg"] = "<svg/>"u8.ToArray(), ["audio/hall.mp3"] = "ID3"u8.ToArray()
        });

        var files = Unpack(build);

        Assert.Equal(shared["files"]!.AsArray().Select(file => (string)file!), files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(string.Join('\n', shared["page"]!.AsArray().Select(line => (string)line!)), files["index.html"]);
        Assert.True(JsonNode.DeepEquals(shared["manifest"], JsonNode.Parse(files["ayrport-game.json"])));
        Assert.True(JsonNode.DeepEquals(shared["story"], JsonNode.Parse(files["story.json"])));
    }

    [Fact]
    public void Scenes_without_choices_follow_each_other()
    {
        var words = string.Join(' ', Enumerable.Repeat("light", 300));
        var (zip, minutes) = StoryBuild.Write(" The lamp ", "en",
            [new("Dusk", $"{words}\r\n\r\n  {words}\n \nThe end of\nthe day.", Svg: Drawing, AltText: "A lamp"), new("Night", "Dark.")]);
        using var build = zip;
        var files = Unpack(build);
        var story = JsonNode.Parse(files["story.json"])!;

        Assert.Equal(4, minutes);
        Assert.Equal(("The lamp", "illustrated-story", "scene-1"), ((string)story["title"]!, (string)story["format"]!, (string)story["start"]!));
        var scene = story["scenes"]![0]!;
        Assert.Equal(3, scene["text"]!.AsArray().Count);
        Assert.Equal("The end of\nthe day.", (string)scene["text"]![2]!);
        Assert.Equal(("scene-2", "A lamp", "art/scene-1.svg"), ((string)scene["next"]!, (string)scene["description"]!, (string)scene["image"]!));
        Assert.Null(story["scenes"]![1]!["next"]);
        Assert.Equal(Drawing, files["art/scene-1.svg"]);
        Assert.DoesNotContain("reader/narration.js", files.Keys);
    }

    [Fact]
    public void With_choices_only_the_ways_that_are_written_exist()
    {
        var story = Story(
            new("Door", "Rain.", "door", [new("Go in", "hall"), new("Wait", "porch")]),
            new("Hall", "Coats.", "hall", Next: "end"), new("Porch", "The rain stops.", "porch"), new("Morning", "Light.", "end"));

        Assert.Equal("interactive-fiction", (string)story["format"]!);
        Assert.Equal(["hall", "porch"], story["scenes"]![0]!["choices"]!.AsArray().Select(choice => (string)choice!["next"]!));
        Assert.Equal("end", (string)story["scenes"]![1]!["next"]!);
        Assert.Null(story["scenes"]![2]!["next"]);
    }

    [Fact]
    public void What_the_reader_could_not_play_is_named()
    {
        StoryScene Door(string first, string second) => new("Door", "Rain.", "door", [new("Go in", first), new("Wait", second)]);
        var (hall, porch) = (new StoryScene("Hall", "Coats.", "hall"), new StoryScene("Porch", "Wind.", "porch"));

        Assert.Contains("cellar, which isn't", Refusal(Door("hall", "cellar"), hall));
        Assert.Contains("Nothing leads to scene porch", Refusal(Door("hall", "hall"), hall, porch));
        Assert.Contains("only moves forward", Refusal(Door("hall", "porch"), hall with { Next = "porch" }, porch with { Next = "hall" }));
        Assert.Contains("only moves forward", Refusal(Door("hall", "porch"), hall with { Next = "door" }, porch));
        Assert.Contains("an id of its own", Refusal(Door("hall", "hall"), hall, hall));
        Assert.Contains("lowercase", Refusal(hall with { Id = "The Hall" }));
        Assert.Contains("two and eight", Refusal(new("Door", "Rain.", "door", [new("Go in", "hall")]), hall));
        Assert.Contains("not both", Refusal(Door("hall", "porch") with { Next = "hall" }, hall, porch));
        Assert.Contains("paragraphs", Refusal(hall with { Text = " \n\n " }));
        Assert.Contains("title", Refusal(hall with { Title = " " }));
        Assert.Contains("altText", Refusal(hall with { Svg = Drawing }));
        foreach (var svg in new[] { "<svg/>", "<html/>", Drawing[..^6], "<!DOCTYPE svg [<!ENTITY a 'b'>]>" + Drawing })
            Assert.Contains("complete SVG", Refusal(hall with { Svg = svg, AltText = "A hall" }));
        Assert.Contains("2 MiB", Refusal([.. Enumerable.Range(0, 5).Select(i => new StoryScene($"Scene {i}", "Rain.",
            Svg: Drawing.Replace("M0 0h9", "M0 0h9" + new string(' ', 500_000)), AltText: "Rain"))]));
        Assert.Contains("title", Assert.Throws<McpException>(() => StoryBuild.Write("", "en", [hall])).Message);
        Assert.Contains("300 scenes", Refusal([.. Enumerable.Repeat(hall, 301)]));
    }

    [Fact]
    public void Scenes_are_read_back_only_when_they_make_the_same_story()
    {
        static (byte[] Story, Dictionary<string, string> Files) Built(params StoryScene[] scenes)
        {
            var files = Unpack(StoryBuild.Write("The lamp", "en", scenes).Zip);
            return (Encoding.UTF8.GetBytes(files["story.json"]), files);
        }

        var (told, drawings) = Built(new("Dusk", "Rain.\n\nWind.", Svg: Drawing, AltText: "A lamp"), new("Night", "Dark."));
        var scenes = StoryBuild.Read(told, drawings)!;
        Assert.Equal([new("Dusk", "Rain.\n\nWind.", "scene-1", null, null, Drawing, "A lamp"), new("Night", "Dark.", "scene-2")], scenes);

        var (chosen, none) = Built(new("Door", "Rain.", "door", [new("Go in", "hall"), new("Wait", "porch")]),
            new("Hall", "Coats.", "hall", Next: "porch"), new("Porch", "Wind.", "porch"));
        scenes = StoryBuild.Read(chosen, none)!;
        Assert.Equal(["hall", "porch"], scenes[0].Choices!.Select(choice => choice.Next));
        Assert.Equal((null, "porch", null), (scenes[0].Next, scenes[1].Next, scenes[2].Next));

        // Without its drawing, with narration, or in another shape, saving the scenes again would lose something.
        Assert.Null(StoryBuild.Read(told, new Dictionary<string, string>()));
        var shared = JsonNode.Parse(File.ReadAllText(Path.Combine(Repository.Root, "test", "fixtures", "story-package.json")))!;
        Assert.Null(StoryBuild.Read(Encoding.UTF8.GetBytes(shared["story"]!.ToJsonString()), new Dictionary<string, string> { ["art/door.svg"] = Drawing }));
        foreach (var other in new[] { "", "[]", "{}", """{"scenes":1}""", """{"scenes":[]}""", """{"scenes":[null]}""", """{"scenes":[{"text":"a"}]}""", """{"scenes":[{"id":{},"text":[1]}]}""" })
            Assert.Null(StoryBuild.Read(Encoding.UTF8.GetBytes(other), new Dictionary<string, string>()));
    }

    /// <summary>The page has the story inside a script element, which nothing in a story may end.</summary>
    [Fact]
    public void Nothing_in_a_story_leaves_the_data_of_its_page()
    {
        using var build = StoryBuild.Write("</title><script>alert(1)</script>", "en",
            [new("</script><script>alert(2)", "<!--<script>$data $title")]).Zip;
        var page = Unpack(build)["index.html"];

        Assert.DoesNotContain("alert(1)</script>", page);
        Assert.DoesNotContain("<script>", page);
        var data = page.Split("""<script id="story-data" type="application/json">""")[1].Split("</script>")[0];
        Assert.Equal("<!--<script>$data $title", JsonDocument.Parse(Encoding.UTF8.GetBytes(data)).RootElement
            .GetProperty("scenes")[0].GetProperty("text")[0].GetString());
    }
}
