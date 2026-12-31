using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;

namespace Ayrport.Tests.Publishing;

/// <summary>What the page of a title says about single files, which come from the list of its file.</summary>
public sealed class WorkFileNotesTests
{
    private const string Head = """
        "id": "7b0f6f0e-3c1f-4f0a-9d55-0f3f7a3d2c11", "version": "1.0.0", "title": "Snow", "language": "en", "creators": [{ "name": "Ada" }], "cover": { "file": "a.jpg", "alt": "Snow" }
        """;

    private static JsonElement? Shown(string files)
    {
        var kept = WorkContents.Keep(JsonElement.Parse($$"""{ {{Head}}, "ayrport.org:files": { "byAi": { "film": 9 } }, "files": {{files}} }"""));
        // An assistant that reads the version gets only what its maker wrote.
        Assert.DoesNotContain(WorkContents.Written(kept).EnumerateObject(), member => member.Name is "files" or "ayrport.org:files");
        var page = WorkFileView.Of(Guid.NewGuid(), new ActiveVersion(Guid.NewGuid(), WorkContents.Read(kept), "f", 1));
        return page.TryGetProperty("files", out var notes) ? notes : null;
    }

    [Fact]
    public void Nothing_is_said_where_the_file_says_nothing() =>
        Assert.Null(Shown("""[{ "path": "index.html", "type": "text/html" }, { "path": "a.jpg", "type": "image/jpeg", "description": "Snow", "digitalSourceType": "digitalCapture" }]"""));

    [Fact]
    public void It_counts_what_an_AI_model_made_by_kind_and_names_no_file()
    {
        var notes = Shown("""
            [
              { "path": "main.js", "type": "text/javascript", "digitalSourceType": "compositeWithTrainedAlgorithmicMedia" },
              { "path": "index.html", "type": "text/html; charset=utf-8", "digitalSourceType": "compositeWithTrainedAlgorithmicMedia" },
              { "path": "index.pck", "type": "application/octet-stream", "digitalSourceType": "compositeSynthetic" },
              { "path": "fox.mp3", "type": "audio/mpeg", "digitalSourceType": "trainedAlgorithmicMedia" },
              { "path": "a.jpg", "type": "image/jpeg", "digitalSourceType": "trainedAlgorithmicMedia" },
              { "path": "b.svg", "type": "image/svg+xml", "digitalSourceType": "trainedAlgorithmicMedia" },
              { "path": "fox.txt", "type": "text/plain", "digitalSourceType": "trainedAlgorithmicMedia" },
              { "path": "story.json", "type": "application/json", "digitalSourceType": "trainedAlgorithmicMedia" },
              { "path": "mine.jpg", "type": "image/jpeg" }
            ]
            """);
        Assert.Equal("""{"byAi":{"picture":2,"sound":1,"text":2},"partlyByAi":{"game":1,"page":1,"code":1}}""", notes?.GetRawText());
    }

    [Fact]
    public void It_credits_files_together_of_which_the_same_is_said()
    {
        var notes = Shown("""
            [
              { "path": "a.jpg", "type": "image/jpeg", "creators": [{ "name": "Ed" }], "license": { "spdx": "CC-BY-4.0" }, "origin": "https://ed.example/a" },
              { "path": "font.woff2", "type": "font/woff2", "copyright": "The font people", "license": { "name": "Font license", "file": "secret/license.txt" } },
              { "path": "b.jpg", "type": "image/jpeg", "creators": [{ "name": "Ed" }], "license": { "spdx": "CC-BY-4.0" }, "origin": "https://ed.example/b" },
              { "path": "c.jpg", "type": "image/jpeg", "creators": [{ "name": "Ed" }], "license": { "spdx": "CC-BY-4.0" }, "origin": "https://ed.example/a" }
            ]
            """);
        Assert.Equal("""
            {"credits":[{"files":{"picture":3},"creators":[{"name":"Ed"}],"license":{"spdx":"CC-BY-4.0"},"origins":["https://ed.example/a","https://ed.example/b"]},{"files":{"font":1},"copyright":"The font people","license":{"name":"Font license"}}]}
            """.Trim(), notes?.GetRawText());
    }

    [Fact]
    public void A_very_long_list_of_credits_is_cut_and_says_so()
    {
        var files = JsonSerializer.Serialize(Enumerable.Range(1, 53).Select(n => new { path = $"{n}.jpg", type = "image/jpeg", copyright = $"Maker {n}" }));
        var notes = Shown(files)!.Value;
        Assert.Equal((WorkFileNotes.MaxCredits, 3), (notes.GetProperty("credits").GetArrayLength(), notes.GetProperty("more").GetInt32()));
    }
}
