using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Asks;
using Ayrport.Application.Works;

namespace Ayrport.Tests.Asks;

/// <summary>What an answer of the AI model can do to a project, and what it can't.</summary>
public sealed class AskProjectTests
{
    private const string Contents = """
        {
          "format": "0.9", "id": "5b0f4a53-9a0c-4b0e-8f0c-2f5a0f6b6d11", "version": "1.2.0", "title": "A shore", "creators": [{ "name": "Mara" }],
          "license": { "name": "Mine" }, "entry": "index.html", "content": { "audience": "everyone", "notes": [] },
          "files": [{ "path": "song.mp3", "creators": [{ "name": "Ben" }] }]
        }
        """;

    internal static readonly string Song = new('a', 64);

    /// <summary>With a song. One without a text is another file like that.</summary>
    internal static JsonElement Project(params (string Path, string? Text)[] files) => JsonSerializer.SerializeToElement(new
    {
        files = files.Append(("song.mp3", null)).Select(file => file.Text is null ? (object)new { path = file.Path, sha256 = Song } : new { path = file.Path, text = file.Text })
    });

    private static readonly AskProject Shore = new(Project(("ayr.json", Contents), ("index.html", "<p>One</p>\n<p>Two</p>\n"), ("main.js", "")));

    private static JsonObject List(AskProject project) => JsonNode.Parse(project.Texts["ayr.json"])!.AsObject();

    private static string? SaidOf(AskProject project, string path) =>
        List(project)["files"]!.AsArray().SingleOrDefault(file => file!["path"]!.ToString() == path)?["digitalSourceType"]?.ToString();

    [Fact]
    public void An_edit_changes_the_one_place_that_it_names()
    {
        var after = Shore.With([new("index.html", "<p>Two</p>", "<p>Too</p>"), new("index.html", "Too", "Three"), new("style.css", "", "p { color: teal; }")]);
        Assert.Equal("<p>One</p>\n<p>Three</p>\n", after.Texts["index.html"]);
        Assert.Equal("p { color: teal; }\n", after.Texts["style.css"]);
        Assert.Equal("<p>Two</p>\n", Shore.With([new("index.html", "<p>One</p>", "")]).Texts["index.html"]);
        Assert.Equal("<p>One</p>\n<p>Two</p>\n", Shore.Texts["index.html"]);
        Assert.Equal(["ayr.json", "index.html", "style.css"], AskProject.Between(Shore, after).Select(change => change.Path));
    }

    [Theory]
    [InlineData("index.html", "Four", "isn't in index.html")]
    [InlineData("index.html", "<p>", "more than once")]
    [InlineData("index.html", "", "is there already")]
    [InlineData("other.html", "Two", "There is no file other.html")]
    [InlineData("song.mp3", "", "isn't a text file")]
    [InlineData("song.wav", "", "Only text files")]
    [InlineData("ayrport.js", "", "This is the SDK")]
    [InlineData("source/source.json", "", "Studio writes this file itself")]
    [InlineData("../index.html", "", "No file of a work can have this name")]
    [InlineData("INDEX.html", "", "Two files have the same name")]
    public void One_that_doesn_t_fit_refuses_all_of_them_and_says_why(string path, string find, string why)
    {
        var misfit = Assert.Throws<MisfitException>(() => Shore.With([new("main.js", "", "let a = 1;"), new(path, find, "x")]));
        Assert.Contains(why, misfit.Message);
    }

    [Fact]
    public void Who_made_it_can_change()
    {
        var after = Shore.With([new("ayr.json", "\"creators\": [{ \"name\": \"Mara\" }]", "\"creators\": [{ \"name\": \"Mara\", \"role\": \"Words\" }, { \"name\": \"Ben\", \"role\": \"Music\" }]")]);
        Assert.Equal(["Mara", "Ben"], List(after)["creators"]!.AsArray().Select(one => one!["name"]!.ToString()));
        Assert.True(Shore.PlaysLike(after));
    }

    [Theory]
    [InlineData("\"1.2.0\"", "\"9.0.0\"", "version")]
    [InlineData("\"everyone\"", "\"mature\"", "content")]
    [InlineData("{ \"name\": \"Mine\" }", "{ \"spdx\": \"CC0-1.0\" }", "license")]
    [InlineData("\"title\": \"A shore\"", "\"title\": \"A shore\", \"date\": \"2020-01-01\"", "date")]
    [InlineData("\"path\": \"song.mp3\"", "\"path\": \"song.mp3\", \"digitalSourceType\": \"digitalCreation\"", "digitalSourceType")]
    public void What_only_the_person_says_is_refused_and_not_quietly_left_out(string find, string replace, string member) =>
        Assert.Contains($"\"{member}\"", Assert.Throws<MisfitException>(() => Shore.With([new("ayr.json", find, replace)])).Message);

    [Fact]
    public void The_list_stays_one_that_can_be_read() =>
        Assert.Throws<MisfitException>(() => Shore.With([new("ayr.json", "{ \"name\": \"Mine\" }", "{ // mine")]));

    [Fact]
    public void What_the_model_wrote_is_said_in_the_file()
    {
        var after = Shore.With([new("index.html", "Two", "Three"), new("main.js", "", "let a = 1;"), new("source/plan.md", "", "A plan")]);
        Assert.Equal("compositeWithTrainedAlgorithmicMedia", SaidOf(after, "index.html"));
        Assert.Equal("trainedAlgorithmicMedia", SaidOf(after, "main.js"));
        Assert.Null(SaidOf(after, "source/plan.md"));
        Assert.Equal("{\"kind\":\"web\"}", JsonNode.Parse(after.Texts["source/source.json"])!.ToJsonString());
        // Its own file, changed again, is still its own.
        Assert.Equal("trainedAlgorithmicMedia", SaidOf(after.With([new("main.js", "1", "2")]), "main.js"));
        Assert.Throws<MisfitException>(() => after.With([new("ayr.json", "\"trainedAlgorithmicMedia\"", "\"digitalArt\"")]));
    }

    [Fact]
    public void The_SDK_comes_along_where_a_page_loads_it()
    {
        Assert.DoesNotContain("ayrport.js", Shore.Texts.Keys);
        var after = Shore.With([new("main.js", "", "import { connect } from './ayrport.js';")]);
        Assert.Equal(FormatSdk.Text, after.Texts["ayrport.js"]);
        Assert.Null(SaidOf(after, "ayrport.js"));
        Assert.DoesNotContain("ayrport.js", after.Open.Select(file => file.Key));
    }

    [Fact]
    public void Only_what_plays_has_to_be_tried_again()
    {
        Assert.True(Shore.PlaysLike(Shore.With([new("source/plan.md", "", "A plan"), new("ayr.json", "A shore", "A bay")])));
        Assert.False(Shore.PlaysLike(Shore.With([new("ayr.json", "\"index.html\"", "\"main.html\"")])));
        Assert.False(Shore.PlaysLike(Shore.With([new("index.html", "Two", "Three")])));
    }

    [Fact]
    public void What_a_build_made_is_not_the_model_s_to_change()
    {
        var game = new AskProject(Project(("ayr.json", Contents), ("index.html", "built"), ("source/main.gd", "pass"),
            ("source/source.json", """{ "kind": "godot", "ayrport.org:build": { "files": ["index.html"] } }""")));
        Assert.True(game.Built);
        Assert.Equal(["ayr.json", "source/main.gd"], game.Open.Select(file => file.Key));
        Assert.Contains("A build makes this file", Assert.Throws<MisfitException>(() => game.With([new("index.html", "built", "x")])).Message);
        var after = game.With([new("source/main.gd", "pass", "quit()"), new("source/hero.gd", "", "pass"), new("source/plan.md", "", "A plan")]);
        Assert.Equal("quit()", after.Texts["source/main.gd"]);
        // The list of the source says who wrote it: ayr.json has only what plays.
        Assert.Equal(game.Texts["ayr.json"], after.Texts["ayr.json"]);
        var source = JsonNode.Parse(after.Texts["source/source.json"])!;
        Assert.Equal(["hero.gd trainedAlgorithmicMedia", "main.gd compositeWithTrainedAlgorithmicMedia"],
            source["files"]!.AsArray().Select(file => $"{file!["path"]} {file["digitalSourceType"]}"));
        Assert.Equal("index.html", source["ayrport.org:build"]!["files"]![0]!.ToString());
        Assert.True(after.Built);
    }

    [Fact]
    public void Pictures_and_recordings_are_named_as_a_page_names_them_with_what_they_show_or_say()
    {
        var project = new AskProject(Project(
            ("ayr.json", """
                { "files": [ { "path": "fox.jpg", "description": "The copy." } ] }
                """),
            ("source/source.json", """
                { "kind": "ayrport.org:vite", "ayrport.org:build": { "files": ["fox.jpg"] },
                  "files": [ { "path": "public/fox.jpg", "description": "A fox." }, { "path": "public/lamp.mp3", "transcript": "public/lamp.txt" },
                    { "path": "map.png", "description": "Made with sk-abcdefghijklmnopqrstuvwxyz123456" } ] }
                """),
            ("source/public/lamp.txt", "The lamp is awake.\n"),
            ("source/public/fox.jpg", null), ("source/public/lamp.mp3", null), ("source/public/font.woff2", null), ("source/map.png", null), ("fox.jpg", null)));
        // What looks like a key stays here.
        Assert.Equal([("song.mp3", ""), ("source/map.png", ""), ("fox.jpg", "A fox."), ("lamp.mp3", "It says: “The lamp is awake.”")], project.Media);
    }

    [Fact]
    public void Lines_that_came_and_went_are_counted()
    {
        Assert.Equal(new("a", 1, 1), Lines.Compare(new("a", "1\n2\n3\n", "1\ntwo\n3\n")));
        Assert.Equal(new("a", 3, 0), Lines.Compare(new("a", null, "1\n2\n3")));
        Assert.Equal(new("a", 0, 2), Lines.Compare(new("a", "1\n2\n3\n", "2\n")));
        Assert.Equal(new("a", 1, 1), Lines.Compare(new("a", "1\n2\n3\n", "2\n3\n1\n")));
    }
}
