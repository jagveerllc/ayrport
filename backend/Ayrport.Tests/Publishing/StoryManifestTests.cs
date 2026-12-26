using System.Text;
using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Publishing;

public sealed class StoryManifestTests
{
    internal const string Manifest = """
        {"schemaVersion":2,"runtime":"web","entrypoint":"index.html","engine":"ayrport-stories",
         "story":{"version":1,"routes":["logbook","postcard"],"excerpts":[
              {"slug":"blue-window","title":"The blue window","durationSeconds":30,"routeId":"postcard"}]}}
        """;

    private static PackageDeclarations Read(string json)
    {
        using var manifest = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return GamePackageManifest.Parse(manifest, ["index.html", "main.js", "main.wasm", "main.pck"]);
    }

    [Fact]
    public void The_reader_can_omit_the_extension_but_a_declaration_must_match_the_publication()
    {
        var plain = GamePackageManifest.Parse(null, ["index.html"]);
        plain.RequireCompatible(PublicationKinds.Game);
        plain.RequireCompatible(PublicationKinds.Story);
        var custom = Read("""{"schemaVersion":2,"runtime":"web","entrypoint":"index.html"}""");
        custom.RequireCompatible(PublicationKinds.Story);

        var game = Read("""{"schemaVersion":2,"runtime":"web","entrypoint":"index.html","gamelets":[]}""");
        game.RequireCompatible(PublicationKinds.Game);
        Assert.Throws<PackageRejectedException>(() => game.RequireCompatible(PublicationKinds.Story));
        var story = Read(Manifest);
        Assert.Empty(story.Gamelets);
        story.RequireCompatible(PublicationKinds.Story);
        Assert.Throws<PackageRejectedException>(() => story.RequireCompatible(PublicationKinds.Game));
        Assert.Throws<PackageRejectedException>(() => plain.RequireCompatible("unknown"));
    }

    [Fact]
    public void Persisted_destinations_and_their_approvals_retain_the_advisory()
    {
        var declarations = Read(Manifest.Replace("\"durationSeconds\"", """
            "suitability":"mature","contentNotes":"Grief","durationSeconds"
            """));
        var story = StoryDeclaration.Read(declarations.Story!.Write());
        Assert.NotNull(story);
        Assert.Equal(["logbook", "postcard"], story.Routes);
        var sample = Assert.Single(story.Excerpts);
        Assert.Equal("mature", sample.Suitability);
        Assert.Equal("Grief", sample.ContentNotes);
        var entry = Assert.Single(declarations.Samples);
        Assert.Equal(sample.AsDeclaration(), entry);
        Assert.Null(entry.AchievementId);
        Assert.Empty(entry.Objective);
        Assert.NotEqual(entry.Digest(), (entry with { RouteId = "logbook" }).Digest());
        Assert.NotEqual(entry.Digest(), (entry with { Suitability = "general" }).Digest());
        Assert.NotEqual(entry.Digest(), (entry with { ContentNotes = "Loss" }).Digest());
    }

    [Fact]
    public void Existing_gamelet_digest_and_wire_shape_are_unchanged()
    {
        var gamelet = new GameletDeclaration("five-lights", "Five", "Light five", 10, null);
        Assert.Equal("f0b678e400a1368f2c9368294a1f0e0becb8dd00df3ab46bf1f54bbc5d3803a5", gamelet.Digest());
        Assert.Equal("""
            {"slug":"five-lights","title":"Five","objective":"Light five","durationSeconds":10,"achievementId":null}
            """, JsonSerializer.Serialize(gamelet, JsonSerializerOptions.Web));
    }

    [Theory]
    [InlineData("\"story\":", "\"story\":null,\"story\":")]
    [InlineData("\"version\":1", "\"version\":1,\"version\":1")]
    [InlineData("\"routeId\":", "\"routeId\":\"logbook\",\"routeId\":")]
    [InlineData("\"routeId\":", "\"objective\":\"win\",\"routeId\":")]
    [InlineData("\"routeId\":", "\"suitability\":null,\"routeId\":")]
    [InlineData("\"routes\":", "\"entrypoint\":\"other.html\",\"routes\":")]
    [InlineData("\"excerpts\":", "\"gamelets\":[],\"excerpts\":")]
    [InlineData("\"logbook\",\"postcard\"", "")]
    [InlineData("The blue window", "The\\nwindow")]
    [InlineData("The blue window", "\\uD800")]
    [InlineData("postcard", "../postcard")]
    [InlineData("postcard", "Postcard")]
    [InlineData("postcard", "scene--id")]
    public void Rejects_ambiguous_values_and_unsupported_entrypoints(string field, string replacement) =>
        Assert.Equal(PackageRejections.InvalidManifest,
            Assert.Throws<PackageRejectedException>(() => Read(Manifest.Replace(field, replacement))).Code);

    [Fact]
    public void Enforces_manifest_route_and_excerpt_limits()
    {
        static string Samples(int count) => JsonSerializer.Serialize(new
        {
            schemaVersion = 2, runtime = "web", entrypoint = "index.html",
            story = new
            {
                version = 1, routes = new[] { "home" },
                excerpts = Enumerable.Range(0, count).Select(i =>
                    new { slug = "sample-" + i, routeId = "home", title = "Sample", durationSeconds = 1 })
            }
        });
        Assert.Equal(20, Read(Samples(20)).Story!.Excerpts.Count);
        Assert.Throws<PackageRejectedException>(() => Read(Samples(21)));
        static string Routes(int count) => Manifest.Replace("\"logbook\",\"postcard\"",
            string.Join(",", Enumerable.Range(1, count - 1).Select(i => $"\"r{i}\"").Append("\"postcard\"")));
        Assert.Equal(256, Read(Routes(256)).Story!.Routes.Count);
        Assert.Throws<PackageRejectedException>(() => Read(Routes(257)));
        Assert.Throws<PackageRejectedException>(() => Read(Manifest.Replace("logbook", new string('a', 65))));
        var boundary = Manifest.PadRight(GamePackageInspector.MaxManifestBytes);
        Assert.NotNull(Read(boundary).Story);
        Assert.Throws<PackageRejectedException>(() => Read(boundary + " "));
    }
}
