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
          "entry": "index.html", "action": "watch"
        }
        """;

    private static JsonElement Project(string list, params object[] more) => JsonSerializer.SerializeToElement(new
    {
        kit = "artifact-v1", recipe = "static-v1",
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

    /// <summary>Otherwise what somebody tried isn't what everybody gets.</summary>
    [Fact]
    public async Task A_test_is_the_version_that_would_be_made()
    {
        var (id, stored, sound) = (Guid.NewGuid(), Guid.NewGuid(), Encoding.UTF8.GetBytes("not text here"));
        var sha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(sound));
        var project = Project(List, new { path = "sounds/rain.mp3", sha256 });
        var test = await ArtifactTestFiles.ReadAsync(project, id, asked =>
        {
            Assert.Equal(sha256, asked);
            return new DraftFile(stored, sound.Length);
        });

        using var file = new MemoryStream();
        var made = await AyrPack.WriteAsync(ProjectParts.Of(project, id, (path, _) => AyrPart.Of(path, sound)), file);
        Assert.Equal((made.Fingerprint, id, "watch"), (test.Fingerprint, test.Contents.Id, test.Contents.Action));
        Assert.Equal(["cover.png", "index.html", "sounds/rain.mp3"], test.Files.Keys.Order(StringComparer.Ordinal));
        Assert.All(test.Files, part => Assert.Equal((made.Find(part.Key)!.Type, made.Find(part.Key)!.Sha256, made.Find(part.Key)!.Size),
            (part.Value.Type, part.Value.Sha256, part.Value.Bytes)));
        Assert.Equal((stored, null), (test.Files["sounds/rain.mp3"].Stored, test.Files["sounds/rain.mp3"].Text));
    }

    [Theory]
    [InlineData("{}", "LIST-2")]
    [InlineData("a tide", "LIST-1")]
    public async Task A_test_is_refused_for_what_a_version_would_be(string list, string rule) =>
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
