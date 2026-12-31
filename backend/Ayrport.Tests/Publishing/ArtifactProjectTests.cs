using System.Text.Json;
using Ayrport.Application.Works;

namespace Ayrport.Tests.Publishing;

public sealed class ArtifactProjectTests
{
    private static JsonElement Project(params string[] paths) =>
        JsonSerializer.SerializeToElement(new
        {
            kit = "artifact-v1", recipe = "static-v1",
            files = paths.Select(path => new { path, text = "Hello" })
        });

    [Theory]
    [InlineData("web-v1", "index.html")]
    [InlineData("static-v1", "ayr.json")]
    [InlineData("godot-v1", "project.godot")]
    public void A_draft_can_be_saved_before_it_can_be_built(string recipe, string entry)
    {
        JsonElement Source(string path, string text) => JsonSerializer.SerializeToElement(new
        {
            kit = "artifact-v1", recipe, starter = "ferry@1", files = new[] { new { path, text } }
        });

        Assert.True(ArtifactProject.Valid(Project()));
        Assert.True(ArtifactProject.Valid(Source(entry, "")));
        Assert.Null(ArtifactProject.CompilerFor(Source(entry, " ")));
        Assert.Null(ArtifactProject.CompilerFor(Source("nested/" + entry, "Ready")));
        Assert.Equal(recipe, ArtifactProject.CompilerFor(Source(entry, "Ready")));
    }

    [Fact]
    public void Binary_references_match_the_exact_set_of_attached_hashes()
    {
        var hash = new string('f', 64);
        var other = new string('a', 64);
        var project = JsonSerializer.SerializeToElement(new
        {
            kit = "artifact-v1", recipe = "static-v1",
            files = new[] { new { path = "img/A.jpg", sha256 = hash }, new { path = "img/B.jpg", sha256 = hash } }
        });
        Assert.True(ArtifactProject.MatchesFiles(project, [hash]));
        Assert.False(ArtifactProject.MatchesFiles(project, []));
        Assert.False(ArtifactProject.MatchesFiles(project, [other]));
        Assert.False(ArtifactProject.MatchesFiles(project, [hash, hash]));
        Assert.False(ArtifactProject.MatchesFiles(project, [hash, other]));
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("A", "a")]
    [InlineData("img/A", "Img/B")]
    [InlineData("img", "IMG/1")]
    [InlineData("img/1", "IMG")]
    public void File_and_folder_aliases_are_refused(string first, string second) =>
        Assert.False(ArtifactProject.Valid(Project(first, second)));

    [Theory]
    [InlineData("")]
    [InlineData("img//name")]
    [InlineData("a./b")]
    [InlineData("/dev/null")]
    [InlineData("image/ asset.png")]
    [InlineData("a/../main.js")]
    [InlineData(".godot/imported/foo")]
    [InlineData("node_modules/lib/a.js")]
    [InlineData("private_key.json")]
    [InlineData("export_credentials.cfg")]
    [InlineData("audio/CON.wav")]
    [InlineData("audio\\bad.mp3")]
    [InlineData("secret.pem")]
    public void Paths_must_be_portable_and_exclude_secrets_and_caches(string path) =>
        Assert.False(ArtifactProject.Valid(Project(path)));

    [Theory]
    [InlineData("""{"kit":"artifact-v1","recipe":"web-v1","starter":"game@01","files":[]}""")]
    [InlineData("""{"kit":"artifact-v1","recipe":"web-v1","env":{},"files":[]}""")]
    [InlineData("""{"kit":"artifact-v1","kit":"artifact-v1","recipe":"web-v1","files":[]}""")]
    [InlineData("""{"kit":"artifact-v1","recipe":"web-v1","files":[{"path":"a","text":"x","text":"y"}]}""")]
    [InlineData("""{"kit":"artifact-v1","recipe":"web-v1","files":[{"path":"a","sha256":"false"}]}""")]
    [InlineData("""{"kit":"artifact-v1","recipe":"web-v1","files":[{"path":"a","text":"x","sha256":null}]}""")]
    [InlineData("""{"kit":"artifact-v1","recipe":"web-v1","files":[{"path":"a","text":"\uD800"}]}""")]
    [InlineData("""{"kit":"artifact-v1","recipe":"unknown","files":[]}""")]
    [InlineData("""{"kit":"\uDFFF","recipe":"web-v1","files":[]}""")]
    public void Unknown_and_ambiguous_fields_fail_closed(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.False(ArtifactProject.Valid(document.RootElement));
        Assert.Null(ArtifactProject.CompilerFor(document.RootElement));
    }

    /// <summary>What a build starts from can have notes, drafts and settings, so it never becomes part of the work.</summary>
    [Theory]
    [InlineData("static-v1", "ayr.json index.html src/main.ts dist/index.html dist/ayr.json")]
    [InlineData("web-v1", "ayr.json index.html")]
    [InlineData("godot-v1", "ayr.json index.html")]
    public void A_work_has_what_was_built_and_what_it_says_about_itself(string recipe, string expected)
    {
        var project = JsonSerializer.SerializeToElement(new
        {
            kit = "artifact-v1", recipe, files = new[] { "ayr.json", "index.html", "src/main.ts", "dist/index.html", "dist/ayr.json",
                "project.godot" }
                .Where(path => recipe == "godot-v1" || path != "project.godot").Select(path => new { path, text = path })
        });
        var files = ArtifactOutput.Files(project).ToArray();
        Assert.Equal(expected.Split(' '), files.Select(file => file.Path));
        Assert.Equal(recipe == "static-v1" ? "index.html" : "dist/index.html", files[1].File.GetProperty("text").GetString());
        Assert.True(ArtifactOutput.Ready(project));
    }

    [Fact]
    public void A_work_needs_a_contents_list_and_something_else()
    {
        static bool Ready(params object[] files) =>
            ArtifactOutput.Ready(JsonSerializer.SerializeToElement(new { kit = "artifact-v1", recipe = "static-v1", files }));
        object page = new { path = "index.html", text = "" };
        Assert.True(Ready(new { path = "ayr.json", text = "{}" }, page));
        Assert.False(Ready(new { path = "ayr.json", text = "{}" }));
        Assert.False(Ready(new { path = "ayr.json", text = " " }, page));
        Assert.False(Ready(new { path = "ayr.json", sha256 = new string('a', 64) }, page));
        Assert.False(Ready(page));
    }
}
