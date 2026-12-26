using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Api;

/// <summary>
/// A page elsewhere or a running game can't change anything through a visitor's browser, not even what an anonymous
/// request may do. Game origins are same-site with the app, so refusing only <c>Sec-Fetch-Site: cross-site</c>
/// wouldn't be enough.
/// </summary>
public sealed class CrossSiteRequestGuardTests
{
    // Development's settings: the app at http://app.ayrport.localhost:4200, games under games.ayrport.localhost.
    private const string AppOrigin = "http://app.ayrport.localhost:4200";
    private const string GameOrigin = "http://g-l0123456789abcdef0123456789abcdef.games.ayrport.localhost:5084";

    [Theory]
    [InlineData("same-site", GameOrigin)]
    [InlineData("same-site", "http://other.ayrport.localhost:4200")]
    [InlineData("same-site", null)]
    [InlineData("cross-site", "https://evil.example")]
    [InlineData("cross-site", "null")]
    public async Task A_game_or_another_site_cannot_post(string site, string? origin)
    {
        await using var factory = Factory();
        var response = await Send(factory, HttpMethod.Post, $"/api/games/{Guid.NewGuid()}/launch", site, origin);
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
        // Past the guard, what a reader's page may not send is the first thing refused.
        var response = await Send(factory, HttpMethod.Post, $"/api/stories/{Guid.NewGuid()}/launch", site, origin);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid-request", await CodeAsync(response));
    }

    [Fact]
    public async Task Every_unsafe_method_and_an_upload_form_are_guarded()
    {
        await using var factory = Factory();
        var path = $"/api/workspaces/ws_x/games/{Guid.NewGuid()}/media";
        var upload = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new MultipartFormDataContent { { new StringContent("logo"), "kind" } }
        };
        upload.Headers.Add("Sec-Fetch-Site", "same-site");
        upload.Headers.Add("Origin", GameOrigin);
        await AssertRefusedAsync(await factory.CreateClient().SendAsync(upload));

        foreach (var method in new[] { HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete })
            await AssertRefusedAsync(await Send(factory, method, path + "/" + Guid.NewGuid(), "same-site", GameOrigin));
        // Reads aren't state changes; the app's own pages and game hosts aren't the API.
        Assert.NotEqual(HttpStatusCode.Forbidden,
            (await Send(factory, HttpMethod.Get, "/api/config", "same-site", GameOrigin)).StatusCode);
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
            request.Content = JsonContent.Create(new { url = "https://elsewhere.example" });
        return factory.CreateClient().SendAsync(request);
    }

    /// <summary>A signed-in player.</summary>
    private static AyrportApiFactory Factory() => new(configure: builder => builder.UseTestSubject("player"));
}
