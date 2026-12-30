using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Works;

namespace Ayrport.Tests.Publishing;

public sealed class GameProjectTests
{
    [Theory]
    [InlineData("lantern")]
    [InlineData("ember")]
    public void Editor_runtime_and_api_agree_on_the_kit(string kit)
    {
        static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name));
        var original = JsonNode.Parse(Fixture($"{kit}-starter.json"))!;
        Assert.True(GameProject.Buildable(JsonSerializer.SerializeToElement(original)));
        foreach (var change in JsonNode.Parse(Fixture($"{kit}-invalid.json"))!.AsArray())
        {
            var project = original.DeepClone();
            var field = change!["at"]!.GetValue<string>();
            var path = field.Split('.');
            var parent = project;
            foreach (var part in path[..^1])
                parent = (int.TryParse(part, out var i) ? parent[i] : parent[part])!;
            parent[path[^1]] = change["value"]!.DeepClone();
            Assert.False(GameProject.Buildable(JsonSerializer.SerializeToElement(project)), field);
        }
    }
}
