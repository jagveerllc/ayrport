using System.Text.Json;
using Ayrport.Api.Suggestions;

namespace Ayrport.Tests.Publishing;

public sealed class NoteSuggestionTests
{
    [Fact]
    public void Only_new_events_in_the_approved_region_are_accepted()
    {
        var score = new ScoreSelection("kit", 92, 3, 4, [3], [new(4, 2, 36, 3, 83)]);
        var request = new SuggestionRequest(Guid.NewGuid(), "track", "notes", "An original fill", null, null, "0", Score: score);
        var task = Assert.IsType<NoteTask>(SuggestionTask.Create(request, default));
        object? Review(params ScoreNote[] notes) => task.Validate(JsonSerializer.SerializeToElement(
            new { safe = true, notes }, JsonSerializerOptions.Web));
        var note = new ScoreNote(4, 5, 36, 2, 55);
        Assert.NotNull(Review(note));
        Assert.Null(Review(note, note));
        Assert.Null(Review(note with { Bar = 3 }));
        Assert.Null(Review(note with { Bar = 5 }));
        Assert.Null(Review(note with { Step = 4 }));
        Assert.Null(Review(note with { Step = 15 }));
        Assert.Null(Review(note with { Pitch = 44 }));
        Assert.Null(SuggestionTask.Create(request with { Score = score with { LockedBars = [4] } }, default));
        Assert.Null(SuggestionTask.Create(request with { Score = score with { Notes = [null!] } }, default));
        Assert.Null(SuggestionTask.Create(request with { Boxes = [] }, default));
        Assert.Null(SuggestionTask.Create(request with { Kind = "story" }, default));
    }
}
