using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Api.Mcp;
using Ayrport.Format;
using Ayrport.Tests.Media;
using ModelContextProtocol;

namespace Ayrport.Tests.Api;

/// <summary>What becomes of the text files that an assistant sends, before they are packed.</summary>
public sealed class WorkFilesTests
{
    private const string Page = "<!doctype html><title>Tide</title>";
    private static readonly Guid Id = Guid.NewGuid();
    private static readonly ListDefaults New = new(Id, First: true, "Tide", "", "Harbor Lab");

    private static async Task<(JsonNode List, IReadOnlyList<AyrPart> Parts)> MadeAsync(string? list = null, ListDefaults? title = null,
        CoverPicture? cover = null, params WorkFile[] more)
    {
        WorkFile[] files = [new("index.html", Page), .. more];
        var parts = WorkFiles.Complete(list is null ? files : [new("ayr.json", list), .. files], title ?? New, cover);
        await using var content = await parts.Single(part => part.Name == "ayr.json").OpenAsync(default);
        return ((await JsonNode.ParseAsync(content))!, parts);
    }

    private static string Refusal(params WorkFile[] files) =>
        Assert.Throws<McpException>(() => WorkFiles.Complete(files, New, null)).Message;

    private static async Task<byte[]> BytesAsync(IReadOnlyList<AyrPart> parts, string name)
    {
        using var bytes = new MemoryStream();
        await using (var content = await parts.Single(part => part.Name == name).OpenAsync(default)) await content.CopyToAsync(bytes);
        return bytes.ToArray();
    }

    [Fact]
    public async Task What_a_first_version_leaves_out_is_filled_in_without_a_guess_about_its_content()
    {
        var (list, parts) = await MadeAsync();
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse($$"""
            {
              "id": "{{Id}}", "format": "1.0", "version": "1.0.0", "title": "Tide", "description": "Tide", "language": "en",
              "creators": [{ "name": "Harbor Lab" }], "entry": "index.html", "content": { "audience": "unknown", "notes": [] },
              "accessibility": { "features": ["unknown"], "hazards": ["unknown"], "controls": ["unknown"] },
              "cover": { "file": "cover.png", "alt": "A plain color." }
            }
            """), list), list.ToJsonString());
        Assert.Equal(PlainCover.Draw(null), await BytesAsync(parts, "cover.png"));
        await AyrPack.CheckAsync(parts);
    }

    [Fact]
    public async Task What_the_assistant_says_stays_and_a_later_version_needs_its_number()
    {
        const string said = """
            {
              "id": "3b1f8a52-7c4e-4d0a-9f26-5e8c1a7d4b90", "format": "1.0", "version": "2.1.0", "title": "Ebb",
              "description": "Low water.",
              "language": "de", "creators": [{ "name": "Mara Example" }], "entry": "index.html?level=1", "color": "#ff8000",
              "example.com:mood": "calm",
              "content": { "audience": "mature", "notes": ["horror"] },
              "accessibility": { "features": ["none"], "hazards": ["flashing"], "controls": ["unknown"] }
            }
            """;
        var (list, parts) = await MadeAsync(said);
        list.AsObject().Remove("cover");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(said), list), list.ToJsonString());
        Assert.Equal(PlainCover.Draw("#ff8000"), await BytesAsync(parts, "cover.png"));

        // Ayrport doesn't choose a number that people read.
        (list, parts) = await MadeAsync(title: New with { First = false, Description = "Of the version before" });
        Assert.Equal((null, "Of the version before"), ((string?)list["version"], (string?)list["description"]));
        Assert.Equal("/version", (await Assert.ThrowsAsync<AyrException>(() => AyrPack.CheckAsync(parts))).Where);
    }

    [Theory]
    [InlineData("import { ayrport } from './ayrport.js';", null, true)]
    [InlineData("console.log('no services');", null, false)]
    [InlineData("import './ayrport.js';", "'my own copy'", false)]
    public async Task The_sdk_comes_along_when_a_file_loads_it(string script, string? own, bool added)
    {
        WorkFile[] more = own is null ? [new("game.js", script)] : [new("game.js", script), new("ayrport.js", own)];
        var (list, parts) = await MadeAsync("""{ "files": [{ "path": "game.js", "description": "The game" }] }""", more: more);
        Assert.Equal(added || own is not null, parts.Any(part => part.Name == "ayrport.js"));
        if (own is not null) Assert.Equal(own, Encoding.UTF8.GetString(await BytesAsync(parts, "ayrport.js")));
        // Whose it is has to be said for what the maker didn't write.
        Assert.Equal(added ? """[{"path":"game.js","description":"The game"},{"path":"ayrport.js","license":{"spdx":"Apache-2.0"}}]"""
            : """[{"path":"game.js","description":"The game"}]""", list["files"]!.ToJsonString());
        await AyrPack.CheckAsync(parts);
    }

    [Fact]
    public async Task The_cover_is_the_picture_that_was_sent_or_the_one_from_before()
    {
        var (png, jpeg) = (TestImages.Png(64, 36), TestImages.Jpeg(64, 36));
        const string drawn = """{ "cover": { "file": "art.svg", "alt": "A wave" } }""";
        var art = new WorkFile("art.svg", "<svg xmlns='http://www.w3.org/2000/svg'/>");
        foreach (var (list, cover, expected) in new (string?, CoverPicture?, string)[]
        {
            (null, new(png, "A boat"), """{"file":"cover.png","alt":"A boat"}"""),
            (null, new(jpeg, null), """{"file":"cover.jpg","alt":"Tide"}"""),
            (drawn, new(png, null), """{"file":"cover.png","alt":"A wave"}"""),
            (drawn, null, """{"file":"art.svg","alt":"A wave"}"""),
            // The one from before gives way to one that the list names and the chat sent.
            (drawn, new(png, "A boat", Kept: true), """{"file":"art.svg","alt":"A wave"}"""),
            (null, new(png, "A boat", Kept: true), """{"file":"cover.png","alt":"A boat"}"""),
            ("""{ "cover": { "file": "gone.png", "alt": "Two boats" } }""", new(png, "A boat", Kept: true),
                """{"file":"cover.png","alt":"Two boats"}""")
        })
        {
            var (made, parts) = await MadeAsync(list, cover: cover, more: art);
            Assert.Equal(expected, made["cover"]!.ToJsonString());
            if (expected.Contains("cover.")) Assert.Equal(cover!.Content, await BytesAsync(parts, (string)made["cover"]!["file"]!));
        }
        Assert.Contains("PNG, JPEG or WebP", (await Assert.ThrowsAsync<McpException>(() =>
            MadeAsync(cover: new("GIF89a"u8.ToArray(), null)))).Message);
    }

    [Theory]
    [InlineData("../index.html", "x", "../index.html")]
    [InlineData("/index.html", "x", "/index.html")]
    [InlineData("https://example.org/index.html", "x", "https:")]
    [InlineData(".env", "x", ".env")]
    [InlineData("credentials.json", "x", "credentials.json")]
    [InlineData("game.exe", "x", "UTF-8 web files")]
    [InlineData("INDEX.html", "x", "unique")]
    [InlineData("notes.txt", "a\0b", "UTF-8 web files")]
    [InlineData("notes.txt", null, "UTF-8 web files")]
    [InlineData("ayr.json", "[]", "one JSON object")]
    [InlineData("ayr.json", "a work", "no JSON")]
    [InlineData("ayr.json", """{ "title": "One", "title": "Two" }""", "no JSON")]
    [InlineData("ayr.json", """{ "cover": { "file": "a.png", "file": "b.png" } }""", "no JSON")]
    public void What_no_work_can_have_is_named(string path, string? content, string reason) =>
        Assert.Contains(reason, Refusal(new("index.html", Page), new(path, content!)));

    [Fact]
    public void There_are_at_most_96_files_with_a_MiB_together()
    {
        Assert.Contains("1 to 96", Refusal());
        WorkFile[] many = [.. Enumerable.Range(0, 96).Select(i => new WorkFile($"{i}.txt", ""))];
        WorkFiles.Check(many);
        Assert.Contains("1 to 96", Refusal([new("index.html", Page), .. many]));
        // In bytes, which are two for this letter.
        WorkFiles.Check([new("a.txt", new string('é', 256 * 1024)), new("b.txt", new string('é', 256 * 1024))]);
        Assert.Contains("1 MiB", Refusal(new("a.txt", new string('é', 256 * 1024)), new("b.txt", new string('é', 256 * 1024 + 1))));
    }
}
