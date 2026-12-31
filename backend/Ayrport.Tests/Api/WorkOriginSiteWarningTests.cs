using Ayrport.Api.Delivery;
using Ayrport.Api.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Api;

/// <summary>
/// The startup warning for work origins on the app's own site (<see cref="WorkOriginSiteWarning"/>): a common parent
/// of two labels or more, except a two-label public suffix under a country code.
/// </summary>
public sealed class WorkOriginSiteWarningTests
{
    /// <summary>
    /// Every HTTPS launch uses a partitioned <c>SameSite=None</c> cookie, on the app's site or not: a work domain
    /// under the app's domain becomes a site of its own once it is on the Public Suffix List. So does one on
    /// <c>*.localhost</c>, which is another site than an app on <c>localhost</c>.
    /// </summary>
    [Theory]
    [InlineData("games.example.net", "https", true)]
    [InlineData("games.example.com", "https", true)]
    [InlineData("games.ayrport.localhost", "http", true)]
    [InlineData("games.ayrport.test", "http", false)]
    public void Every_secure_launch_uses_a_partitioned_cookie(string works, string scheme, bool partitioned)
    {
        var delivery = new WorkDeliverySettings(Options.Create(new WorkDeliveryOptions
        {
            RootDomain = works, AppOrigin = $"{scheme}://app.example.com", Scheme = scheme
        }));
        var cookie = WorkDeliveryEndpoints.SessionCookieOptions(delivery, DateTimeOffset.UtcNow.AddHours(1));
        Assert.True(cookie.HttpOnly);
        Assert.Null(cookie.Domain);
        Assert.Equal("/", cookie.Path);
        Assert.Equal(partitioned, cookie.Secure);
        Assert.Equal(partitioned ? SameSiteMode.None : SameSiteMode.Lax, cookie.SameSite);
        Assert.Equal(partitioned, cookie.Extensions.Contains("Partitioned"));
    }

    /// <summary>Where a work can leave a cookie for another one, but nowhere that the app, or a service next to it, has its own.</summary>
    [Theory]
    [InlineData("example-games.net", "https://app.example.com", "example-games.net")]
    [InlineData("play.example-games.net", "https://app.example.com", "play.example-games.net,example-games.net")]
    [InlineData("games.example.com", "https://app.example.com", "games.example.com")]
    [InlineData("games.example.com", "https://example.com", "games.example.com")]
    [InlineData("games.localhost", "http://localhost:8080", "games.localhost")]
    public void Cookies_are_taken_away_only_where_works_alone_can_have_left_them(string works, string app, string domains)
    {
        var delivery = new WorkDeliverySettings(Options.Create(new WorkDeliveryOptions
        {
            RootDomain = works, AppOrigin = app, Scheme = new Uri(app).Scheme
        }));
        Assert.Equal(domains.Split(','), delivery.CookieDomains);
    }

    [Theory]
    [InlineData("games.example.com", "https://app.example.com", "example.com")]
    [InlineData("games.example.com", "https://example.com", "example.com")]
    [InlineData("play.games.example.org", "https://app.example.org:8443", "example.org")]
    [InlineData("g.ayrport.example.co.uk", "https://app.ayrport.example.co.uk", "ayrport.example.co.uk")]
    [InlineData("games.example.co.uk", "https://app.example.co.uk", "example.co.uk")]
    [InlineData("Works.Example.COM", "https://APP.example.com", "example.com")]
    public void Work_origins_on_the_apps_site_are_named(string rootDomain, string appOrigin, string site) =>
        Assert.Equal(site, WorkOriginSiteWarning.SharedSite(rootDomain, appOrigin));

    [Theory]
    [InlineData("example-games.net", "https://app.example.com")]
    [InlineData("games.example-usercontent.com", "https://app.example.com")]
    [InlineData("games.other.co.uk", "https://app.example.co.uk")]
    [InlineData("games.other.com.au", "https://app.example.com.au")]
    [InlineData("games.example.com", "https://203.0.113.9")]
    [InlineData("games.example.com", "not an origin")]
    public void Work_origins_on_a_site_of_their_own_are_not(string rootDomain, string appOrigin) =>
        Assert.Null(WorkOriginSiteWarning.SharedSite(rootDomain, appOrigin));
}
