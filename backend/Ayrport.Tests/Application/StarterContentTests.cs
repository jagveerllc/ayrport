using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Application;

public sealed class StarterContentTests
{
    private static readonly JsonElement Project = JsonSerializer.SerializeToElement(new
    {
        kit = "artifact-v1", recipe = "static-v1", files = new[] { new { path = "index.html", text = "<p>A story</p>" } }
    });

    [Fact]
    public void Only_artifact_projects_can_be_created()
    {
        Assert.True(StarterContent.Valid(Project));
        Assert.False(StarterContent.Valid(JsonSerializer.SerializeToElement(new { format = "game/project.v1" })));
    }

    [Fact]
    public void Starters_must_be_self_contained()
    {
        Assert.False(StarterContent.Valid(JsonSerializer.SerializeToElement(new
        {
            kit = "artifact-v1", recipe = "static-v1", files = new object[]
            {
                new { path = "index.html", text = "<video>" },
                new { path = "film.webm", sha256 = new string('a', 64) }
            }
        })));
    }
}
