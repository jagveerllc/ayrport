using System.Text.Json;
using Ayrport.Api.Delivery;
using Ayrport.Application.Works;
using Microsoft.Extensions.Configuration;

namespace Ayrport.Tests.Api;

public sealed class ManagedBuildTests
{
    [Theory]
    [InlineData("https://builds.example/v1/", true)]
    [InlineData("https://user@builds.example/", false)]
    [InlineData("http://builds.example/", false)]
    [InlineData("https://builds.example/jobs", false)]
    [InlineData("https://builds.example/jobs/?target=other", false)]
    public void Only_a_fixed_authenticated_gateway_can_receive_sources(string url, bool allowed)
    {
        var config = new ConfigurationManager { ["ArtifactBuilds:Gateway"] = url };
        Assert.False(ManagedBuild.Enabled(config));
        config["ArtifactBuilds:Token"] = "test";
        Assert.Equal(allowed, ManagedBuild.Enabled(config));
    }

    [Theory]
    [InlineData("web-v1", "index.html")]
    [InlineData("godot-v1", "project.godot")]
    public void Only_the_generated_directory_is_a_release(string recipe, string entry)
    {
        var files = new List<object> { new { path = entry, text = "private" }, new { path = "src/code.ts", text = "private" } };
        JsonElement Project() => JsonSerializer.SerializeToElement(new { kit = "artifact-v1", recipe, files });
        Assert.False(ArtifactOutput.Ready(Project()));
        files.Add(new { path = "ayr.json", text = "{}" });
        Assert.False(ArtifactOutput.Ready(Project()));
        files.Add(new { path = "dist/index.html", text = "approved" });
        files.Add(new { path = "dist/assets/main.js", text = "script" });
        Assert.True(ArtifactOutput.Ready(Project()));
        var output = ArtifactOutput.Files(Project()).ToArray();
        Assert.Equal(["ayr.json", "index.html", "assets/main.js"], output.Select(file => file.Path));
        Assert.Equal("approved", output[1].File.GetProperty("text").GetString());
    }
}
