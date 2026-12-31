using System.Text;
using System.Text.Json;
using Ayrport.Api.Delivery;
using Ayrport.Application.Works;
using Ayrport.Format;
using Ayrport.Infrastructure.Works;

namespace Ayrport.Tests.Api;

public sealed class ArtifactTestFilesTests
{
    private const string List = """
        {
          "version": "1.0.0", "title": "Tide", "description": "Watch it.", "language": "en", "creators": [{ "name": "Mara Example" }],
          "entry": "index.html", "uses": ["saves"]
        }
        """;

    private static JsonElement Project(string list, params object[] more) => JsonSerializer.SerializeToElement(new
    {
        files = new object[] { new { path = "ayr.json", text = list }, new { path = "index.html", text = "<h1>Tide</h1>" } }.Concat(more)
    });

    [Theory]
    [InlineData("http", 80, "")]
    [InlineData("https", 443, "")]
    [InlineData("https", null, "")]
    [InlineData("http", 8080, ":8080")]
    [InlineData("https", 8443, ":8443")]
    public void Studio_test_origin_matches_browser_port_serialization(string scheme, int? port, string suffix)
    {
        var settings = new WorkDeliverySettings(Microsoft.Extensions.Options.Options.Create(new WorkDeliveryOptions
        {
            Scheme = scheme, RootDomain = "tests.example", Port = port, AppOrigin = "https://app.example"
        }));
        var id = Guid.NewGuid();
        var expected = $"{scheme}://t-{id:N}.tests.example{suffix}";
        Assert.Equal(expected, ArtifactTests.Origin(settings, id));
        Assert.NotEqual(expected, ArtifactTests.Origin(settings, Guid.NewGuid()));
    }

    /// <summary>What is half written about a work keeps nobody from playing it, and is no part of the test.</summary>
    [Theory]
    [InlineData(List)]
    [InlineData("""
        {
          "format": "1.0", "title": "", "creators": [{ "name": "" }], "license": {}, "translations": { "x": {} }, "cover": { "file": "moon.png" },
          "entry": "index.html", "uses": ["saves"], "files": [{ "path": "index.html", "description": "", "type": "text/html" }]
        }
        """)]
    public async Task A_test_has_the_files_of_the_draft_and_what_its_list_says_about_playing(string list)
    {
        var (id, stored, sound) = (Guid.NewGuid(), Guid.NewGuid(), Encoding.UTF8.GetBytes("not text here"));
        var sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(sound));
        var project = Project(list, new { path = "sounds/rain.mp3", sha256 }, new { path = "Cover.png", text = "no picture" });
        var test = await ArtifactTestFiles.ReadAsync(project, id, asked =>
        {
            Assert.Equal(sha256, asked);
            return new DraftFile(stored, sound.Length);
        });

        Assert.Equal((id, "A test", "saves"), (test.Contents.Id, test.Contents.Title, Assert.Single(test.Contents.Uses!)));
        Assert.Equal(["Cover.png", "a-cover.png", "index.html", "sounds/rain.mp3"], test.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("audio/mpeg", sha256, (long)sound.Length, stored, null), (test.Files["sounds/rain.mp3"].Type, test.Files["sounds/rain.mp3"].Sha256,
            test.Files["sounds/rain.mp3"].Bytes, test.Files["sounds/rain.mp3"].Stored, test.Files["sounds/rain.mp3"].Text));
        Assert.Equal("text/html", test.Files["index.html"].Type);
    }

    [Theory]
    [InlineData("{}", "LIST-2")]
    [InlineData("a tide", "LIST-1")]
    public async Task A_test_is_refused_for_what_keeps_it_from_playing(string list, string rule) =>
        Assert.Equal(rule, (await Assert.ThrowsAsync<AyrException>(() =>
            ArtifactTestFiles.ReadAsync(Project(list), Guid.NewGuid(), _ => throw new InvalidOperationException()))).Rule);

    [Fact]
    public void The_test_ends_if_the_draft_release_or_asset_set_changes()
    {
        var revision = Guid.NewGuid();
        var draft = new WorkDraft(Project(List), null, revision, DateTimeOffset.UtcNow, "4", []);
        bool Current(WorkDraft? edited, long counter = 4) =>
            ArtifactTestFiles.Current(new DraftSnapshot(edited, counter), revision, 4);
        Assert.True(Current(draft));
        Assert.False(Current(null));
        Assert.False(Current(draft, 5));
        Assert.False(Current(draft with { Revision = Guid.NewGuid() }));
        Assert.False(Current(draft with { ReleaseRevision = "3" }));
        Assert.False(Current(draft with { Files = [new string('a', 64)] }));
        Assert.False(Current(draft with { Content = Project(" ") }));
    }
}
