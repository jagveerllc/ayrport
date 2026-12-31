using System.Text;
using System.Text.Json.Nodes;
using Ayrport.Api.Delivery;
using Ayrport.Format;
using Ayrport.Infrastructure.Works;

namespace Ayrport.Tests.Asks;

public sealed class WorkPlayerTests
{
    [Fact]
    public void A_report_says_for_each_screen_how_far_it_came_and_what_went_wrong()
    {
        var screens = WorkPlayer.Read("""
            { "runs": [
              { "screen": "wide", "played": "alone", "started": true, "finished": { "result": "won" }, "pictures": [{ "name": "start", "text": "A shore" }],
                "problems": [{ "kind": "error", "severity": "error", "text": "moon is not defined", "file": "main.js", "line": 4, "rule": "PLAY-1" },
                  { "kind": "small", "severity": "warning", "text": "A small button" }] },
              { "screen": "wide", "played": "again", "started": true, "problems": [{ "kind": "error", "severity": "error", "text": "It starts anew" }] },
              { "screen": "wide", "preview": "short", "played": "alone", "started": true, "problems": [{ "kind": "end", "severity": "error", "text": "It has no end" }] },
              { "screen": "sideways", "played": "alone", "started": false, "problems": [{ "kind": "end", "severity": "error", "text": "It has no end" }] } ] }
            """);
        Assert.Equal([("wide", true, "won"), ("phone", false, null)], screens.Select(screen => (screen.Screen, screen.Started, screen.End)));
        Assert.Equal(["moon is not defined (main.js:4) [PLAY-1]", "Opened again with what it saved: It starts anew", "The preview “short”: It has no end"], screens[0].Errors);
        Assert.Equal(["start: A shore"], screens[0].Seen);
        // That the whole work has no end is said once, by `End`.
        Assert.Empty(screens[1].Errors);
    }

    [Fact]
    public void Words_of_a_work_stay_short()
    {
        var problems = string.Join(',', Enumerable.Range(0, 50).Select(at => $$"""{ "kind": "error", "severity": "error", "text": "{{at}}{{new string('x', 9000)}}" }"""));
        var screen = Assert.Single(WorkPlayer.Read($$"""{ "runs": [{ "screen": "wide", "played": "alone", "started": true, "problems": [{{problems}}] }] }"""));
        Assert.Equal((20, 500), (screen.Errors.Count, screen.Errors.Max(error => error.Length)));
        Assert.Throws<InvalidDataException>(() => WorkPlayer.Read("""{ "runs": [{ "screen": "wide", "played": "again", "started": true }] }"""));
    }

    [Fact]
    public async Task Who_made_it_is_not_asked_before_a_test()
    {
        const string contents = """{ "format": "0.9", "title": "A shore", "description": " ", "creators": [{ "name": "" }], "entry": "index.html" }""";
        List<AyrPart> parts = [AyrPart.Of("ayr.json", Encoding.UTF8.GetBytes(contents)), AyrPart.Of("index.html", "<!doctype html><title>A shore</title>"u8.ToArray())];
        ProjectParts.LeaveOutMakers(parts, contents, Guid.NewGuid());
        var list = JsonNode.Parse(await TextAsync(parts.Single(part => part.Name == "ayr.json")))!;
        // What it is called is the work's own, and what is missing isn't a mistake yet.
        Assert.Equal(("A shore", "A test", "A test"), (list["title"]!.ToString(), list["description"]!.ToString(), list["creators"]![0]!["name"]!.ToString()));
        await AyrPack.CheckAsync(parts, CancellationToken.None);
    }

    private static async Task<string> TextAsync(AyrPart part)
    {
        await using var stream = await part.OpenAsync(CancellationToken.None);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}
