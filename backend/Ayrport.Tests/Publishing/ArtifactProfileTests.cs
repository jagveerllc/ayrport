using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Publishing;

public sealed class ArtifactProfileTests
{
    private const string Header = """{"schemaVersion":3,"runtime":"web","entrypoint":"index.html" """;

    [Fact]
    public void SharedReleaseVectorsAgreeAndRoundTrip()
    {
        var path = Path.Combine(Repository.Root, "spec", "artifacts", "vectors.json");
        using var fixtures = JsonDocument.Parse(File.ReadAllBytes(path));
        foreach (var fixture in fixtures.RootElement.EnumerateArray())
        {
            var input = fixture.GetProperty("release");
            if (!fixture.GetProperty("valid").GetBoolean())
            {
                Assert.Throws<PackageRejectedException>(() => ArtifactProfile.Parse(input));
                continue;
            }

            var profile = ArtifactProfile.Parse(input);
            var json = profile.ToJson();
            Assert.Equal(json, ArtifactProfile.Read(json)!.ToJson());
            if (fixture.GetProperty("name").GetString() != "mixed") continue;
            Assert.Equal("listen", profile.Action);
            Assert.Equal(["music", "fiction"], profile.Categories);
            Assert.Equal("progress", Assert.Single(profile.Capabilities));
            Assert.Equal("harbor", profile.Previews[1].RouteId);
            Assert.Equal("Signal the ferry", profile.Previews[2].Objective);
            Assert.Equal(["index.js", "index.wasm", "data/index.pck"], profile.Previews[2].Shared!);
        }
    }

    [Fact]
    public void MinimalReleaseHasStableDefaults()
    {
        Assert.Null(ArtifactProfile.Read(null));
        var profile = ArtifactProfile.Read(Header + "}")!;
        Assert.Equal("""{"schemaVersion":3,"runtime":"web","entrypoint":"index.html","action":"explore","categories":[],"capabilities":[],"routes":[],"previews":[]}""",
            profile.ToJson());
    }

    [Theory]
    [InlineData("\"action\":null")]
    [InlineData("\"runtime\":\"web\"")]
    [InlineData("\"categories\":[\"a--b\"]")]
    [InlineData("\"routes\":[\"here\",\"here\"]")]
    [InlineData("\"routes\":[\"here\\n\"]")]
    [InlineData("\"capabilities\":[\"progress\",\"progress\"]")]
    [InlineData("\"previews\":null")]
    [InlineData("\"previews\":[{\"slug\":\"a\",\"mode\":\"view\",\"title\":\"a\",\"durationSeconds\":1,\"objective\":null}]")]
    public void InvalidReleaseFieldsAreRejected(string fields) => Reject(Header + "," + fields + "}");

    [Theory]
    [InlineData("\"title\":\"duplicate\"")]
    [InlineData("\"unknown\":true")]
    [InlineData("\"objective\":\"find\"")]
    [InlineData("\"mode\":\"clip\"")]
    public void ExtraPreviewFieldsAreRejected(string fields) =>
        Reject(Header + ",\"previews\":[{\"slug\":\"a\",\"mode\":\"view\",\"title\":\"a\",\"durationSeconds\":1," + fields + "}]}");

    [Fact]
    public void EnforcesLengthAndArrayLimits()
    {
        const string preview = """{"slug":"a","mode":"view","title":"a","durationSeconds":1}""";
        var release = Header + ",\"previews\":[" + preview + "]}";
        var title = string.Concat(Enumerable.Repeat("🌊", 80));
        Assert.Equal(title, ArtifactProfile.Read(release.Replace("\"title\":\"a\"", $"\"title\":\"{title}\""))!.Previews[0].Title);
        foreach (var invalid in new[] { title + "x", "  ", "a\\u2028b", "\\ud800" })
            Reject(release.Replace("\"title\":\"a\"", $"\"title\":\"{invalid}\""));
        Reject(Header + ",\"routes\":[\"" + new string('x', 65) + "\"]}");
        Reject(Header + ",\"categories\":" + JsonSerializer.Serialize(Enumerable.Range(0, 13).Select(i => $"c{i}")) + "}");
        Reject(Header + ",\"routes\":" + JsonSerializer.Serialize(Enumerable.Range(0, 257).Select(i => $"r{i}")) + "}");
    }

    private static void Reject(string json) =>
        Assert.Equal(PackageRejections.InvalidManifest, Assert.Throws<PackageRejectedException>(() => ArtifactProfile.Read(json)).Code);
}
