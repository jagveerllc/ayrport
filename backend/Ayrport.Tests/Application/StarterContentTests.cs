using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Application;

public sealed class StarterContentTests
{
    private static bool Valid(params object[] files) =>
        StarterContent.Valid(JsonSerializer.SerializeToElement(new { kit = "artifact-v1", recipe = "static-v1", files }));

    [Fact]
    public void A_title_starts_with_its_contents_list_and_no_picture_or_sound_of_another_title()
    {
        var contents = new { path = "ayr.json", text = "{}" };
        Assert.True(Valid(contents, new { path = "index.html", text = "<p>A story</p>" }));
        Assert.False(Valid(new { path = "index.html", text = "<p>A story</p>" }));
        Assert.False(Valid(contents, new { path = "index.html", text = "<video>" },
            new { path = "film.webm", sha256 = new string('a', 64) }));
        Assert.False(StarterContent.Valid(JsonSerializer.SerializeToElement(new { format = "game/project.v1" })));
    }
}
