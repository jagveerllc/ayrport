using System.Text.Json;
using Ayrport.Api.Endpoints;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;

namespace Ayrport.Tests.Api;

public sealed class PublicTitleHtmlTests
{
    [Theory]
    [InlineData("play", "game", "VideoGame")]
    [InlineData("read", "story", "CreativeWork")]
    [InlineData("read", "poem", "CreativeWork")]
    [InlineData("view", "illustration", "VisualArtwork")]
    [InlineData("listen", "music", "MusicRecording")]
    [InlineData("listen", "podcast", "AudioObject")]
    [InlineData("watch", "animation", "VideoObject")]
    [InlineData("explore", "game", "CreativeWork")]
    public void Public_title_markup_uses_the_release_action_and_escapes_authored_content(
        string action, string category, string schema)
    {
        const string title = "Waves & </script><script>alert(1)</script>";
        var maker = new ProfileSummary("ws-1", ProfileKinds.Team, "tide-works", null, null);
        var work = new WorkCard(Guid.NewGuid(), "waves", title, "A <story>", action, [category], [], maker, [],
            new(ContentRating.ForEveryone, []), "/cover", "A \"photo\"", null, null);
        var data = PublicTitleHtml.StructuredData(work, StubAccounts.App);
        var json = data[(data.IndexOf('>') + 1)..data.IndexOf("</script>", StringComparison.Ordinal)];
        Assert.DoesNotContain("<script", json);
        using var doc = JsonDocument.Parse(json);
        var canonical = "https://app.example.test/u/tide-works/waves";
        Assert.Equal(title, doc.RootElement.GetProperty("name").GetString());
        Assert.Equal(schema, doc.RootElement.GetProperty("@type").GetString());
        Assert.Equal(canonical, doc.RootElement.GetProperty("url").GetString());
        Assert.Equal(category, Assert.Single(doc.RootElement.GetProperty("keywords").EnumerateArray()).GetString());
        Assert.Equal(action == "play", doc.RootElement.TryGetProperty("gamePlatform", out _));
        var body = PublicTitleHtml.Body(new(work, "Press <enter>", [new("/shot", "A <screen>")], [work]), StubAccounts.App);
        Assert.DoesNotContain("<script", body);
        Assert.Contains("A &lt;story&gt;", body);
        Assert.Contains("Press &lt;enter&gt;", body);
        Assert.Contains("A &lt;screen&gt;", body);
        Assert.Contains("alt=\"A &quot;photo&quot;\"", body);
        Assert.Contains("href=\"/artifacts\"", body);
        Assert.Contains($"href=\"{canonical}\"", body);
    }
}
