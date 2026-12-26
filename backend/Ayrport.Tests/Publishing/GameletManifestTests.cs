using System.Text;
using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Publishing;

public sealed class GameletManifestTests
{
    private const string Valid = """{"slug":"five-lights","title":"Five","objective":"Light five","durationSeconds":10}""";

    private static IReadOnlyList<GameletDeclaration> Read(string declarations)
    {
        var json = $$"""
            {"schemaVersion":2,"runtime":"web","engine":"godot","entrypoint":"index.html",
             "gamelets":{{declarations}}}
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return GamePackageManifest.Parse(stream, ["index.html"]).Gamelets;
    }

    [Fact]
    public void Accepts_up_to_twenty_named_entries()
    {
        static string Rows(int count) =>
            "[" + string.Join(",", Enumerable.Range(1, count).Select(n => Valid.Replace("five-lights", $"level-{n}"))) + "]";
        var rows = Read(Rows(20));
        Assert.Equal(20, rows.Count);
        Assert.Equal("level-20", rows[^1].Slug);
        Assert.Equal(20, rows.Select(r => r.Digest()).Distinct().Count());
        Assert.Empty(Read("[]"));
        Assert.Throws<PackageRejectedException>(() => Read(Rows(21)));
        Assert.Throws<PackageRejectedException>(() => Read($"[{Valid},{Valid}]"));
        Assert.Throws<PackageRejectedException>(() => Read("null"));
    }

    [Theory]
    [InlineData("five-lights", "bad--slug")]
    [InlineData("five-lights", "other.html#level")]
    [InlineData("five-lights", "Five")]
    [InlineData("Light five", "  ")]
    [InlineData("10", "10.2")]
    [InlineData("10", "121")]
    [InlineData("10", "4")]
    [InlineData("10", "10,\"durationSeconds\":5")]
    [InlineData("10", "10,\"achievementId\":\"!invalid\"")]
    [InlineData("10", "10,\"url\":\"other.html\"")]
    [InlineData("10", "10,\"html\":\"arbitrary game\"")]
    public void Refuses_ambiguous_and_external_modes(string field, string replacement)
    {
        var error = Assert.Throws<PackageRejectedException>(() => Read("[" + Valid.Replace(field, replacement) + "]"));
        Assert.Equal(PackageRejections.InvalidManifest, error.Code);
    }
}
