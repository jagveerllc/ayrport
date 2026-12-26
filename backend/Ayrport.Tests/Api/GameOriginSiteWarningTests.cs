using Ayrport.Api.Delivery;
using Ayrport.Api.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Api;

/// <summary>
/// The startup warning for game origins on the app's own site (<see cref="GameOriginSiteWarning"/>): a common parent
/// of two labels or more, except a two-label public suffix under a country code.
/// </summary>
public sealed class GameOriginSiteWarningTests
{
    /// <summary>
    /// Every HTTPS launch uses a partitioned <c>SameSite=None</c> cookie, on the app's site or not: a game domain
    /// under the app's domain becomes a site of its own once it is on the Public Suffix List. So does one on
    /// <c>*.localhost</c>, which is another site than an app on <c>localhost</c>.
    /// </summary>
    [Theory]
    [InlineData("games.example.net", "https", true)]
    [InlineData("games.example.com", "https", true)]
    [InlineData("games.ayrport.localhost", "http", true)]
    [InlineData("games.ayrport.test", "http", false)]
    public void Every_secure_launch_uses_a_partitioned_cookie(string games, string scheme, bool partitioned)
    {
        var delivery = new GameDeliverySettings(Options.Create(new GameDeliveryOptions
        {
            RootDomain = games, AppOrigin = $"{scheme}://app.example.com", Scheme = scheme
        }));
        var cookie = GameDeliveryEndpoints.SessionCookieOptions(delivery, DateTimeOffset.UtcNow.AddHours(1));
        Assert.True(cookie.HttpOnly);
        Assert.Null(cookie.Domain);
        Assert.Equal("/", cookie.Path);
        Assert.Equal(partitioned, cookie.Secure);
        Assert.Equal(partitioned ? SameSiteMode.None : SameSiteMode.Lax, cookie.SameSite);
        Assert.Equal(partitioned, cookie.Extensions.Contains("Partitioned"));
    }

    [Theory]
    [InlineData("games.example.com", "https://app.example.com", "example.com")]
    [InlineData("games.example.com", "https://example.com", "example.com")]
    [InlineData("play.games.example.org", "https://app.example.org:8443", "example.org")]
    [InlineData("g.ayrport.example.co.uk", "https://app.ayrport.example.co.uk", "ayrport.example.co.uk")]
    [InlineData("games.example.co.uk", "https://app.example.co.uk", "example.co.uk")]
    [InlineData("Games.Example.COM", "https://APP.example.com", "example.com")]
    public void Game_origins_on_the_apps_site_are_named(string rootDomain, string appOrigin, string site) =>
        Assert.Equal(site, GameOriginSiteWarning.SharedSite(rootDomain, appOrigin));

    [Theory]
    [InlineData("example-games.net", "https://app.example.com")]
    [InlineData("games.example-usercontent.com", "https://app.example.com")]
    [InlineData("games.other.co.uk", "https://app.example.co.uk")]
    [InlineData("games.other.com.au", "https://app.example.com.au")]
    [InlineData("games.example.com", "https://203.0.113.9")]
    [InlineData("games.example.com", "not an origin")]
    public void Game_origins_on_a_site_of_their_own_are_not(string rootDomain, string appOrigin) =>
        Assert.Null(GameOriginSiteWarning.SharedSite(rootDomain, appOrigin));
}
