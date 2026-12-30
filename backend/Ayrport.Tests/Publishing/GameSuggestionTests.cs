using System.Text.Json;
using Ayrport.Api.Suggestions;

namespace Ayrport.Tests.Publishing;

public sealed class GameSuggestionTests
{
    private static readonly JsonElement Course = JsonSerializer.SerializeToElement(new
    {
        format = "game/project.v1", kit = "ember-v1", simulation = 1, seed = 817112,
        levels = new[]
        {
            new
            {
                id = "summit", name = "Private title", grip = 7, assist = false, controls = "buttons",
                markers = new[]
                {
                    new { id = "arch", kind = "gate", x = 0, width = 32 },
                    new { id = "rock", kind = "hazard", x = 0, width = 32 }
                },
                points = new[] { new { id = "first", x = 8 } }
            }
        }
    });

    private static readonly SuggestionRequest Tune = new(Guid.NewGuid(), "game", "tune", "Easier with one thumb",
        Guid.NewGuid(), null, "1", LevelId: "summit",
        Settings: [new("width", 32, "arch"), new("assist", 0), new("thumb", 0), new("bend", 8, "first")]);

    [Fact]
    public void Only_reviewed_values_leave_and_only_existing_targets_can_change()
    {
        var task = Assert.IsType<GameTask>(SuggestionTask.Create(Tune, Course));
        foreach (var secret in new[] { "Private title", "arch", "first", "summit", "817112", "grip", "rock" })
            Assert.DoesNotContain(secret, task.Question.Prompt);
        Assert.Contains(Tune.Brief, task.Question.Prompt);
        Assert.False(task.Question.Repair);
        var edits = new[] { new { index = 0, value = 40 }, new { index = 2, value = 1 } };
        var result = task.Validate(JsonSerializer.SerializeToElement(new { safe = true, edits }))!;
        Assert.Equal(new GameSetting("width", 40, "arch"), result.Edits[0]);
        Assert.Equal(new GameSetting("thumb", 1), result.Edits[1]);
        Assert.Null(task.Validate(JsonSerializer.SerializeToElement(new { safe = false, edits })));
        Assert.Null(task.Validate(JsonSerializer.SerializeToElement(new { safe = true, edits, path = "/seed" })));
        Assert.Null(SuggestionTask.Create(Tune with { LevelId = "absent" }, Course));
        Assert.Null(SuggestionTask.Create(Tune with { SceneId = "a" }, Course));
        Assert.Null(SuggestionTask.Create(Tune with { Brief = "https://example.org" }, Course));
        foreach (var bad in new GameSetting[] { new("width", 33, "arch"), new("gate", 0, "rock"),
                     new("width", 32, "missing"), new("seed", 817112), new("grip", 7, "arch") })
            Assert.Null(SuggestionTask.Create(Tune with { Settings = [bad] }, Course));
    }

    [Theory]
    [InlineData("""[{"index":4,"value":1}]""")]
    [InlineData("""[{"index":1,"value":2}]""")]
    [InlineData("""[{"index":1,"value":1},{"index":1,"value":1}]""")]
    [InlineData("""[{"index":0,"value":7}]""")]
    [InlineData("""[{"index":0,"value":33,"target":"rock"}]""")]
    [InlineData("""[{"index":3,"value":8}]""")]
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
        var lantern = JsonSerializer.SerializeToElement(new
        {
            format = "game/project.v1", kit = "lantern-v1", simulation = 1, jump = 12,
            levels = new[] { new { id = "summit", rules = new[] { new { id = "open", seconds = 10 } } } }
        });
        Assert.Null(GameTask.Prepare(Tune, lantern));
        Assert.NotNull(GameTask.Prepare(Tune with { Settings = [new("jump", 12), new("timer", 10, "open")] }, lantern));
    }
}
