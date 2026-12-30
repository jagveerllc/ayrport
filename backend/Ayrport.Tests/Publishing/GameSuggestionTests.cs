using System.Text.Json;
using Ayrport.Api.Suggestions;

namespace Ayrport.Tests.Publishing;

public sealed class GameSuggestionTests
{
    private static JsonElement Starter(string kit) => JsonSerializer.Deserialize<JsonElement>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, kit + "-starter.json")));

    private static readonly JsonElement Course = Starter("ember");

    private static readonly SuggestionRequest Tune = new(Guid.NewGuid(), "game", "tune", "Easier with one thumb",
        Guid.NewGuid(), null, "1", LevelId: "dusk",
        Settings: [new("width", 32, "gate-1"), new("assist", 0), new("thumb", 0), new("bend", 9, "bend-2")]);

    [Fact]
    public void Only_reviewed_values_leave_and_only_existing_targets_can_change()
    {
        var task = Assert.IsType<GameTask>(SuggestionTask.Create(Tune, Course));
        foreach (var secret in new[] { "Dusk Slalom", "gate-1", "bend-2", "dusk", "1707", "grip", "sweep-1" })
            Assert.DoesNotContain(secret, task.Question.Prompt);
        Assert.Contains(Tune.Brief, task.Question.Prompt);
        Assert.False(task.Question.Repair);
        var edits = new[] { new { index = 0, value = 36 }, new { index = 2, value = 1 } };
        var result = task.Validate(JsonSerializer.SerializeToElement(new { safe = true, edits }))!;
        Assert.Equal(new GameSetting("width", 36, "gate-1"), result.Edits[0]);
        Assert.Equal(new GameSetting("thumb", 1), result.Edits[1]);
        Assert.Null(task.Validate(JsonSerializer.SerializeToElement(new { safe = false, edits })));
        Assert.Null(task.Validate(JsonSerializer.SerializeToElement(new { safe = true, edits, path = "/seed" })));
        Assert.Null(SuggestionTask.Create(Tune with { LevelId = "absent" }, Course));
        Assert.Null(SuggestionTask.Create(Tune with { SceneId = "a" }, Course));
        Assert.Null(SuggestionTask.Create(Tune with { Brief = "https://example.org" }, Course));
        foreach (var bad in new GameSetting[] { new("width", 33, "gate-1"), new("gate", 8, "sweep-1"),
                     new("width", 32, "missing"), new("seed", 1707), new("grip", 6, "gate-1") })
            Assert.Null(SuggestionTask.Create(Tune with { Settings = [bad] }, Course));
    }

    [Theory]
    [InlineData("""[{"index":4,"value":1}]""")]
    [InlineData("""[{"index":1,"value":2}]""")]
    [InlineData("""[{"index":1,"value":1},{"index":1,"value":1}]""")]
    [InlineData("""[{"index":0,"value":7}]""")]
    [InlineData("""[{"index":0,"value":33,"target":"sweep-1"}]""")]
    [InlineData("""[{"index":3,"value":9}]""")]
    [InlineData("""[{"index":0,"value":60}]""")] // In range, but this gate would cross the edge.
    [InlineData("[]")]
    public void Unknown_duplicate_noop_or_out_of_bounds_edits_are_rejected(string edits)
    {
        var task = GameTask.Prepare(Tune, Course)!;
        using var answer = JsonDocument.Parse($$"""{"safe":true,"edits":{{edits}}}""");
        Assert.Null(task.Validate(answer.RootElement));
    }

    [Fact]
    public void Starter_uses_brief_alone_and_lantern_uses_its_own_controls()
    {
        var input = Tune with { Action = "starter", Settings = null, LevelId = null };
        var choose = GameTask.Prepare(input, Course)!;
        Assert.DoesNotContain("settings", choose.Question.Prompt);
        Assert.Null(choose.Validate(JsonSerializer.SerializeToElement(new { safe = true, kit = "other" })));
        Assert.Equal("ember-v1", choose.Validate(JsonSerializer.SerializeToElement(new { safe = true, kit = "ember-v1" }))!.Kit);
        Assert.Null(SuggestionTask.Create(Tune with { Action = "starter" }, Course));
        var lantern = Starter("lantern");
        Assert.Null(GameTask.Prepare(Tune, lantern));
        var task = GameTask.Prepare(Tune with
        {
            LevelId = "summit", Settings = [new("jump", 12), new("timer", 10, "open")]
        }, lantern)!;
        var answer = JsonSerializer.SerializeToElement(new { safe = true, edits = new[] { new { index = 1, value = 15 } } });
        Assert.Equal(new GameSetting("timer", 15, "open"), Assert.Single(task.Validate(answer)!.Edits));
    }
}
