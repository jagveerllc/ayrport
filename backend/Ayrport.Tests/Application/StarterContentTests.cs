using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Application;

public sealed class StarterContentTests
{
    private static readonly JsonElement Project = JsonSerializer.SerializeToElement(new
    {
        kit = "artifact-v1", recipe = "static-v1", files = new[] { new { path = "index.html", text = "<p>A story</p>" } }
    });

    [Theory]
    [InlineData("poem")]
    [InlineData("story")]
    [InlineData("track")]
    [InlineData("image")]
    public void Only_artifact_projects_can_be_created(string kind)
    {
        Assert.True(StarterContent.Valid("game", Project));
        Assert.False(StarterContent.Valid(kind, Project));
        Assert.False(new CatalogOptions(["game", kind]).Enabled(kind));
        Assert.False(new CreateGameCommandValidator().Validate(
            new CreateGameCommand("writer", "studio", null, "Demo", "", kind)).IsValid);
    }

    [Fact]
    public void Starters_must_be_self_contained()
    {
        Assert.False(StarterContent.Valid("game", JsonSerializer.SerializeToElement(new
        {
            kit = "artifact-v1", recipe = "static-v1", files = new object[]
            {
                new { path = "index.html", text = "<video>" },
                new { path = "film.webm", sha256 = new string('a', 64) }
            }
        })));
        Assert.False(StarterContent.Valid("game", JsonSerializer.SerializeToElement(new { format = "game/project.v1" })));
    }
}
