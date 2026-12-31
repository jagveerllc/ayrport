using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Api;

/// <summary>
/// A page elsewhere or a running work can't change anything through a visitor's browser, not even what an anonymous
/// request may do. Work origins are same-site with the app, so refusing only <c>Sec-Fetch-Site: cross-site</c>
/// wouldn't be enough.
/// </summary>
public sealed class CrossSiteRequestGuardTests
{
    // Development's settings: the app at http://app.ayrport.localhost:4200, works under games.ayrport.localhost.
    private const string AppOrigin = "http://app.ayrport.localhost:4200";
    private const string WorkOrigin = "http://g-l0123456789abcdef0123456789abcdef.games.ayrport.localhost:5084";
    private static string LaunchPath => $"/api/works/{Guid.NewGuid()}/launch";

    [Theory]
    [InlineData("same-site", WorkOrigin)]
    [InlineData("same-site", "http://other.ayrport.localhost:4200")]
    [InlineData("same-site", null)]
    [InlineData("cross-site", "https://evil.example")]
    [InlineData("cross-site", "null")]
    public async Task A_work_or_another_site_cannot_post(string site, string? origin)
    {
        await using var factory = Factory();
        var response = await Send(factory, HttpMethod.Post, LaunchPath, site, origin);
        await AssertRefusedAsync(response);
    }

    [Theory]
    [InlineData("same-origin", AppOrigin)]
    [InlineData("same-site", AppOrigin)]
    [InlineData("none", null)]
    [InlineData(null, null)]
    public async Task The_app_and_other_clients_pass(string? site, string? origin)
    {
        await using var factory = Factory();
        var response = await Send(factory, HttpMethod.Post, LaunchPath, site, origin);
        // The launch itself refuses what it was sent, which takes no database.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Only a preview can be loaded ahead.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Only_the_installations_website_passes_on_a_choice_about_analytics()
    {
        var settings = AyrportApiFactory.Production(new()
        {
            ["App:PublicUrl"] = "https://app.example.com",
            ["Analytics:Enabled"] = "true",
            ["Analytics:Website"] = "https://example.com",
            ["Analytics:MeasurementId"] = "G-ABC12345XY",
            ["Analytics:ApiSecret"] = new string('t', 22)
        });
        await using var factory = new AyrportApiFactory(settings, "Production");
        using var client = factory.CreateClient();
        client.BaseAddress = new Uri("https://app.example.com");
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-site");
        client.DefaultRequestHeaders.Add("Sec-Fetch-Mode", "cors");
        client.DefaultRequestHeaders.Add("Origin", "https://play.games.example.com");
        const string path = "/api/measurement/consent";
        await AssertRefusedAsync(await client.PostAsync(path, null));
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.Add("Origin", "https://example.com");
        await AssertRefusedAsync(await client.PostAsync($"/api/works/{Guid.NewGuid()}/launch", null));
        long expiry = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 900;
        var response = await client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["consent"] = $"v1.yes.{expiry}",
            ["context"] = $"v1.G-ABC12345XY.123.456.789.{expiry}"
        }));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("https://example.com", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Equal(2, response.Headers.GetValues("Set-Cookie").Count());
        Assert.All(response.Headers.GetValues("Set-Cookie"), value => Assert.DoesNotContain("domain=", value));
        var revoked = await client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        Assert.Equal(3, revoked.Headers.GetValues("Set-Cookie").Count());
    }

    [Fact]
    public async Task Every_unsafe_method_and_an_upload_form_are_guarded()
    {
        await using var factory = Factory();
        var path = $"/api/workspaces/ws_x/works/{Guid.NewGuid()}/media";
        var upload = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new MultipartFormDataContent { { new StringContent("logo"), "kind" } }
        };
        upload.Headers.Add("Sec-Fetch-Site", "same-site");
        upload.Headers.Add("Origin", WorkOrigin);
        await AssertRefusedAsync(await factory.CreateClient().SendAsync(upload));

        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
            await AssertRefusedAsync(await Send(factory, method, path + "/" + Guid.NewGuid(), "same-site", WorkOrigin));
        // Reads aren't state changes; the app's own pages and work hosts aren't the API.
        Assert.NotEqual(HttpStatusCode.Forbidden,
            (await Send(factory, HttpMethod.Get, "/api/config", "same-site", WorkOrigin)).StatusCode);
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("cross-site-request", await CodeAsync(response));
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static Task<HttpResponseMessage> Send(AyrportApiFactory factory, HttpMethod method, string path,
        string? site, string? origin)
    {
        var request = new HttpRequestMessage(method, path);
        if (site is not null)
            request.Headers.Add("Sec-Fetch-Site", site);
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        if (method == HttpMethod.Post)
            request.Content = JsonContent.Create(new { ahead = true });
        return factory.CreateClient().SendAsync(request);
    }

    /// <summary>A signed-in player.</summary>
    private static AyrportApiFactory Factory() => new(configure: builder => builder.UseTestSubject("player"));
}
