using System.Text.Json;
using Ayrport.Api.Suggestions;

namespace Ayrport.Tests.Publishing;

public sealed class LayoutSuggestionTests
{
    [Fact]
    public void Layout_admits_only_the_selected_boxes_and_plain_colors()
    {
        var request = new SuggestionRequest(Guid.NewGuid(), "image", "layout", "Even spacing", null, null, "0",
            Boxes: [new(20, 30, 128, 96, "#fcfcfc"), new(0, 0, 64, 64, null)]);
        var task = Assert.IsType<LayoutTask>(SuggestionTask.Create(request, default));
        object? Review(int index, string fill) => task.Validate(JsonSerializer.SerializeToElement(
            new { safe = true, edits = new[] { new { index, x = 10, y = 30, fill } } }));
        Assert.NotNull(Review(0, "#bb2200"));
        Assert.Null(Review(1, "#bb2200"));
        Assert.Null(Review(0, "url(x)"));
        Assert.Null(Review(2, ""));
        Assert.Null(SuggestionTask.Create(request with { Boxes = [null!] }, default));
        Assert.Null(SuggestionTask.Create(request with { SceneId = "extra" }, default));
    }
}
