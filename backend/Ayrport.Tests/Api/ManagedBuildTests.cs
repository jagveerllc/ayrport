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
        Assert.False(BuildGateway.Address(config) is not null);
        config["ArtifactBuilds:Token"] = "test";
        Assert.Equal(allowed, BuildGateway.Address(config) is not null);
    }

    /// <summary>A builder gets what the work is made of, never what the last build made: that would come back as if it were written.</summary>
    [Fact]
    public void A_build_starts_from_the_source_and_from_what_somebody_wrote_beside_it()
    {
        const string source = """{ "kind": "godot", "ayrport.org:build": { "files": ["index.html", "index.pck"] } }""";
        var project = JsonSerializer.SerializeToElement(new
        {
            files = new[] { "ayr.json", "about/cover.webp", "index.html", "index.pck", "source/source.json", "source/project.godot", "source/ayr.json", "source/scenes/main.tscn", "scenes/main.tscn" }
                .Select(path => new { path, text = path == "source/source.json" ? source : path })
        });
        var input = ManagedBuild.Input(project, WorkProject.Build(project)!).ToDictionary(file => file.Name, file => file.File.GetProperty("text").GetString());
        Assert.Equal(["about/cover.webp", "ayr.json", "project.godot", "scenes/main.tscn"], input.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("ayr.json", "source/scenes/main.tscn"), (input["ayr.json"], input["scenes/main.tscn"]));
    }
}
