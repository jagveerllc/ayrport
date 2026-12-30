using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Application;

public sealed class StarterContentTests
{
    private static JsonElement Poem(string text) =>
        JsonSerializer.SerializeToElement(new { edition = new { text }, pictures = new { } });

    private static object Scene(string id, string next = "-", params object[] choices) => new
    {
        id, title = "At sea", text = "At dusk.\n\nA call from below.", next, choices,
        durationSeconds = 9, description = "", captions = ""
    };

    private static JsonElement Story(params object[] scenes) => JsonSerializer.SerializeToElement(new
    {
        story = new
        {
            formatVersion = 1, id = "starter", title = "New title", language = "en", scenes, excerpts = Array.Empty<object>()
        },
        files = new { }
    });

    [Fact]
    public void Accepts_the_editors_text_only_poem_linear_and_branching_shapes()
    {
        Assert.True(StarterContent.Valid("poem", Poem("Paper boats\n    pears.\n\nالماء")));
        Assert.True(StarterContent.Valid("story", Story(Scene("platform", ""), Scene("letter"))));
        Assert.True(StarterContent.Valid("story", Story(
            Scene("ring", "-", new { id = "speak", label = "Give your name", next = "echo" },
                new { id = "listen", label = "Listen", next = "music" }),
            Scene("echo", "choice"), Scene("music", ""),
            Scene("choice", "-", new { id = "guide", label = "Describe the road", next = "lights" },
                new { id = "stay", label = "Stay", next = "dawn" }),
            Scene("lights"), Scene("dawn"))));
    }

    [Theory]
    [InlineData("story", """{"story":{},"files":{}}""")]
    [InlineData("poem", """{"edition":{"text":"x","mediaIds":42},"pictures":{}}""")]
    [InlineData("poem", """{"edition":{"text":"x"},"pictures":{"a":"hash"}}""")]
    [InlineData("poem", """{"edition":{"text":"x","text":"y"},"pictures":{}}""")]
    [InlineData("poem", """{"edition":{"text":3},"pictures":{}}""")]
    [InlineData("poem", """{"edition":{"text":null},"pictures":{}}""")]
    [InlineData("poem", """{"edition":{"text":"x"}}""")]
    [InlineData("image", """{"edition":{"text":"x"},"pictures":{}}""")]
    public void Rejects_malformed_or_nontext_starters(string kind, string json) =>
        Assert.False(StarterContent.Valid(kind, JsonSerializer.Deserialize<JsonElement>(json)));

    [Fact]
    public void Rejects_extra_media_and_null_scene_entries()
    {
        var scene = new
        {
            id = "one", title = "A call", text = "Ring.", next = "-", choices = Array.Empty<object>(),
            durationSeconds = 9, description = "", captions = "", image = "art/bell.png"
        };
        Assert.False(StarterContent.Valid("story", Story(scene)));
        Assert.False(StarterContent.Valid("story", Story(Scene("one", ""), null!)));
    }

    [Fact]
    public void Rejects_missing_unreachable_duplicate_and_cyclic_destinations()
    {
        Assert.False(StarterContent.Valid("story", Story(Scene("one", "missing"))));
        Assert.False(StarterContent.Valid("story", Story(Scene("one", ""))));
        Assert.False(StarterContent.Valid("story", Story(Scene("one"), Scene("two"))));
        Assert.False(StarterContent.Valid("story", Story(Scene("one", ""), Scene("one"))));
        Assert.False(StarterContent.Valid("story", Story(Scene("one", ""), Scene("two", "one"))));
        Assert.False(StarterContent.Valid("story", Story(Scene("one", "-",
            new { id = "see", label = "A", next = "two" }, new { id = "see", label = "B", next = "two" }), Scene("two"))));
    }

    [Fact]
    public void Applies_plain_text_and_utf8_limits()
    {
        Assert.False(StarterContent.Valid("poem", Poem("  ")));
        Assert.False(StarterContent.Valid("poem", Poem("bad\0text")));
        Assert.True(StarterContent.Valid("poem", Poem(new string('é', 32768))));
        Assert.False(StarterContent.Valid("poem", Poem(new string('é', 32769))));
    }
}
