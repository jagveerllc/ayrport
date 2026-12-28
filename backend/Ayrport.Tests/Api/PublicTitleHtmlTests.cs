using System.Text.Json;
using Ayrport.Api.Endpoints;
using Ayrport.Application.Works;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Api;

public sealed class PublicTitleHtmlTests
{
    [Theory]
    [InlineData("game", "VideoGame", "games")]
    [InlineData("story", "CreativeWork", "stories")]
    [InlineData("poem", "CreativeWork", "poetry")]
    [InlineData("image", "VisualArtwork", "graphics")]
    [InlineData("track", "MusicRecording", "music")]
    public void Public_title_markup_preserves_the_canonical_url_and_escapes_authored_content(string kind, string schema, string path)
    {
        const string title = "Waves & </script><script>alert(1)</script>";
        var work = new WorkCard(Guid.NewGuid(), kind, title, "A <story>", null, null, "en", [], null, "/cover", "A \"photo\"",
            null, 78, null);
        var data = PublicTitleHtml.StructuredData(work, StubAccounts.App);
        var json = data[(data.IndexOf('>') + 1)..data.IndexOf("</script>", StringComparison.Ordinal)];
        Assert.DoesNotContain("<script", json);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(title, doc.RootElement.GetProperty("name").GetString());
        Assert.Equal(schema, doc.RootElement.GetProperty("@type").GetString());
        Assert.Equal($"https://app.example.test/{path}/{work.Id}", doc.RootElement.GetProperty("url").GetString());
        if (kind == "story") Assert.Equal("Story", doc.RootElement.GetProperty("genre").GetString());
        if (kind == "poem") Assert.Equal("Poetry", doc.RootElement.GetProperty("genre").GetString());
        if (kind == "track") Assert.Equal("PT1M18S", doc.RootElement.GetProperty("duration").GetString());
        var body = PublicTitleHtml.Body(new(work, "Press <enter>", [new("/shot", "A <screen>")], [work]), StubAccounts.App);
        Assert.DoesNotContain("<script", body);
        Assert.Contains("A &lt;story&gt;", body);
        Assert.Contains("Press &lt;enter&gt;", body);
        Assert.Contains("A &lt;screen&gt;", body);
        Assert.Contains($"href=\"https://app.example.test/{path}/{work.Id}\"", body);
    }
}
