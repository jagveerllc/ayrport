using System.Text.Json;
using Ayrport.Application.Works;

namespace Ayrport.Tests.Publishing;

/// <summary>What somebody writes in Studio is an unpacked <c>.ayr</c> file.</summary>
public sealed class WorkProjectTests
{
    private static JsonElement Project(params object[] files) => JsonSerializer.SerializeToElement(new { files });
    private static JsonElement Named(params string[] paths) => Project([.. paths.Select(path => new { path, text = "Hello" })]);

    [Fact]
    public void Binary_references_match_the_exact_set_of_attached_hashes()
    {
        var hash = new string('f', 64);
        var other = new string('a', 64);
        var project = Project(new { path = "img/A.jpg", sha256 = hash }, new { path = "img/B.jpg", sha256 = hash });
        Assert.True(WorkProject.MatchesFiles(project, [hash]));
        Assert.False(WorkProject.MatchesFiles(project, []));
        Assert.False(WorkProject.MatchesFiles(project, [other]));
        Assert.False(WorkProject.MatchesFiles(project, [hash, hash]));
        Assert.False(WorkProject.MatchesFiles(project, [hash, other]));
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("A", "a")]
    [InlineData("img", "IMG/1")]
    [InlineData("img/1", "IMG")]
    public void File_and_folder_aliases_are_refused(string first, string second) =>
        Assert.False(WorkProject.Valid(Named(first, second)));

    [Fact]
    public void Folders_may_differ_only_in_case() => Assert.True(WorkProject.Valid(Named("img/A", "Img/B")));

    [Theory]
    [InlineData("")]
    [InlineData("img//name")]
    [InlineData("a./b")]
    [InlineData("/dev/null")]
    [InlineData("image/ asset.png")]
    [InlineData("a/../main.js")]
    [InlineData("node_modules/lib/a.js")]
    [InlineData("source/.git/config")]
    [InlineData("audio/CON.wav")]
    [InlineData("audio\\bad.mp3")]
    [InlineData("secret.pem")]
    public void Paths_must_be_portable_and_exclude_secrets_and_caches(string path) =>
        Assert.False(WorkProject.Valid(Named(path)));

    [Theory]
    [InlineData("""{"files":[],"kit":"other"}""")]
    [InlineData("""{"files":[],"files":[]}""")]
    [InlineData("""{"files":[{"path":"a","text":"x","text":"y"}]}""")]
    [InlineData("""{"files":[{"path":"a","sha256":"false"}]}""")]
    [InlineData("""{"files":[{"path":"a","text":"x","sha256":null}]}""")]
    [InlineData("""{"files":[{"path":"a","text":"\uD800"}]}""")]
    [InlineData("""{"files":[{"path":"\uDFFF","text":"a"}]}""")]
    [InlineData("""{"files":[{"path":"a"}]}""")]
    [InlineData("""{"files":{}}""")]
    [InlineData("{}")]
    public void Unknown_and_ambiguous_fields_fail_closed(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.False(WorkProject.Valid(document.RootElement));
        Assert.False(WorkProject.Ready(document.RootElement));
        Assert.Null(WorkProject.Build(document.RootElement));
    }

    /// <summary>An unfinished draft can be saved. To be played, it needs what it says of itself and something to play.</summary>
    [Fact]
    public void A_work_needs_a_contents_list_and_something_else()
    {
        object list = new { path = "ayr.json", text = "{}" }, page = new { path = "index.html", text = "" };
        Assert.True(WorkProject.Valid(Project()));
        Assert.True(WorkProject.Ready(Project(list, page)));
        Assert.False(WorkProject.Ready(Project(list)));
        Assert.False(WorkProject.Ready(Project(list, new { path = "source/index.html", text = "" })));
        Assert.False(WorkProject.Ready(Project(new { path = "ayr.json", text = " " }, page)));
        Assert.False(WorkProject.Ready(Project(new { path = "ayr.json", sha256 = new string('a', 64) }, page)));
        Assert.False(WorkProject.Ready(Project(page)));
    }

    [Theory]
    [InlineData("""{ "kind": "godot" }""", "godot-v1")]
    [InlineData("""{ "kind": "ayrport.org:vite", "ayrport.org:build": { "files": ["index.html", "game.js", 3] } }""", "web-v1", "game.js", "index.html")]
    [InlineData("""{ "kind": "godot", "ayrport.org:build": "all" }""", "godot-v1")]
    [InlineData("""{ "kind": "web" }""", null)]
    [InlineData("""{ "kind": "example.com:other" }""", null)]
    [InlineData("""{ "kind": 3 }""", null)]
    [InlineData("""{ "kind": "godot" """, null)]
    [InlineData("[]", null)]
    [InlineData(null, null)]
    public void The_source_part_says_how_the_work_is_built_and_what_the_last_build_made(string? list, string? recipe, params string[] made)
    {
        object page = new { path = "index.html", text = "" };
        var build = WorkProject.Build(list is null ? Project(page) : Project(page, new { path = "source/source.json", text = list }));
        Assert.Equal(recipe, build?.Recipe);
        Assert.Equal(made, build?.Made.Order(StringComparer.Ordinal) ?? Enumerable.Empty<string>());
    }
}
