using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Ayrport.Api.Delivery;
using Ayrport.Api.Startup;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Api;

/// <summary>
/// The per-caller policies count a signed-in person by subject and an anonymous caller by the address the trusted
/// proxy forwarded, so one busy caller behind the ingress doesn't stop everyone else's launches, uploads,
/// browsing or images. Ticket redemptions and live-connection handshakes carry no token: their routes only guard
/// against floods from one address, and count each player in the handler (<see cref="SubjectRateLimitPostgresTests"/>).
/// </summary>
public sealed class RateLimitPartitionTests
{
    /// <summary>What a caller may do so many times at once, and how many more each second brings.</summary>
    public static TheoryData<string, int, int> Policies => new()
    {
        // Every one is answered before any database work in this host.
        { Launch, RateLimits.LaunchBurst, RateLimits.LaunchesPerSecond },
        { "POST /api/workspaces/ws_rate/uploads", 5, 0 }
    };

    private const string Launch = "POST /api/works/{work}/launch";

    /// <summary>Each limited route and the name of its limit.</summary>
    public static TheoryData<string, string, string> Routes => new()
    {
        { "POST", LaunchPages.Session, "work-session" },
        { "GET", "/api/works/{workId:guid}/rooms/{roomId:guid}/socket", "socket-connect" },
        { "GET", "/api/works", "catalog" },
        { "GET", "/api/works/{workId:guid}", "catalog" },
        { "GET", "/api/works/{workId:guid}/media/{mediaId:guid}/{rendition}", "media-bytes" },
        { "HEAD", "/api/works/{workId:guid}/media/{mediaId:guid}/{rendition}", "media-bytes" },
        { "GET", "/api/workspaces/{workspaceId}/works/{workId:guid}/media/{mediaId:guid}/{rendition}", "media-bytes" },
        { "HEAD", "/api/workspaces/{workspaceId}/works/{workId:guid}/media/{mediaId:guid}/{rendition}", "media-bytes" },
        { "POST", "/api/workspaces/{workspaceId}/works/", "title-changes" },
        { "PUT", "/api/workspaces/{workspaceId}/works/{workId:guid}", "title-changes" },
        { "PUT", "/api/workspaces/{workspaceId}/works/{workId:guid}/publication", "title-changes" },
        { "POST", "/api/workspaces/{workspaceId}/works/{workId:guid}/delete", "title-changes" },
        { "PATCH", "/api/workspaces/{workspaceId}/works/{workId:guid}/media/{mediaId:guid}", "edits" },
        { "DELETE", "/api/workspaces/{workspaceId}/works/{workId:guid}/media/{mediaId:guid}", "edits" },
        { "PUT", "/api/collections/{id:guid}", "edits" },
        { "PUT", "/api/collections/{id:guid}/cover/", "media-upload" },
        { "GET", "/api/collections/{id:guid}/cover/{pictureId:guid}/{rendition}", "media-bytes" },
        { "PUT", "/api/jams/{id:guid}/entries/{workId:guid}", "edits" }
    };

    [Fact]
    public async Task PlayReportsCapTheIncomingBody()
    {
        await using var factory = Factory();
        using var client = factory.CreateClient();
        var routes = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        var report = Assert.Single(routes, route =>
            route.RoutePattern.RawText == "/api/works/{workId:guid}/launches/{launchId:guid}/report");
        Assert.Equal(32 * 1024L, report.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Each_route_has_its_limit(string method, string pattern, string policy)
    {
        await using var factory = Factory();
        factory.CreateClient();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        var endpoint = Assert.Single(endpoints, e => e.RoutePattern.RawText == pattern &&
            e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(method) == true);
        // The limit is the shared packages' own record, whose text has its name.
        Assert.Contains(endpoint.Metadata, limit => limit.ToString()!.Contains($"Name = {policy},"));
    }

    [Theory]
    [InlineData("POST " + LaunchPages.Session)]
    [InlineData("GET /api/works/{work}/rooms/{room}/socket")]
    public async Task Redemptions_and_handshakes_are_guarded_per_address_only_against_floods(string route)
    {
        await using var factory = Factory();
        var client = factory.CreateClient();
        // Different people, one address: the guard counts the address (the handler counts each player).
        for (var i = 0; i < RateLimits.AddressGuardPerMinute; i++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests,
                (await Send(client, route, "203.0.113.8", "player-" + i)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Send(client, route, "203.0.113.8", "ada")).StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await Send(client, route, "198.51.100.3", null)).StatusCode);
    }

    [Fact]
    public async Task Browsing_the_catalog_is_a_bucket_per_caller_that_normal_paging_never_empties()
    {
        await using var factory = Factory();
        var client = factory.CreateClient();
        // This cursor is refused before any database work, after the limiter.
        const string route = "GET /api/works?cursor=none";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var allowed = 0;
        HttpStatusCode last = default;
        while (allowed < RateLimits.CatalogBurst + RateLimits.CatalogPerSecond * (clock.Elapsed.TotalSeconds + 2))
        {
            last = (await Send(client, route, "203.0.113.7", "ada")).StatusCode;
            if (last == HttpStatusCode.TooManyRequests) break;
            Assert.Equal(HttpStatusCode.BadRequest, last);
            allowed++;
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        Assert.True(allowed >= RateLimits.CatalogBurst, $"only {allowed} requests before 429");
        // Someone else behind the same address, and an anonymous caller from it, browse on.
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(client, route, "203.0.113.7", "grace")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(client, route, "203.0.113.7", null)).StatusCode);
        // The bucket refills: two a second.
        await Task.Delay(TimeSpan.FromSeconds(1.2));
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(client, route, "203.0.113.7", "ada")).StatusCode);
    }

    [Theory]
    [MemberData(nameof(Policies))]
    public async Task Signed_in_callers_behind_one_address_each_have_their_own_allowance(string route, int burst, int perSecond)
    {
        await using var factory = Factory();
        var client = factory.CreateClient();
        await SpendAsync(client, route, "203.0.113.7", "ada", burst, perSecond);

        // Another person, from the same address (the proxy's, when it isn't trusted), still gets through.
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await Send(client, route, "203.0.113.7", "grace")).StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await Send(client, route, "203.0.113.7", null)).StatusCode);
    }

    [Fact]
    public async Task Anonymous_callers_count_by_their_forwarded_address()
    {
        await using var factory = Factory();
        var client = factory.CreateClient();
        await SpendAsync(client, Launch, "198.51.100.1", null, RateLimits.LaunchBurst, RateLimits.LaunchesPerSecond);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, (await Send(client, Launch, "198.51.100.2", null)).StatusCode);
    }

    /// <summary>Asks until the caller is refused, which must be neither before the allowance is used nor long after.</summary>
    private static async Task SpendAsync(HttpClient client, string route, string address, string? subject, int burst, int perSecond)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var allowed = 0;
        while ((await Send(client, route, address, subject)).StatusCode != HttpStatusCode.TooManyRequests)
            Assert.True(++allowed <= burst + perSecond * (clock.Elapsed.TotalSeconds + 2), $"{allowed} requests without 429");
        Assert.True(allowed >= burst, $"only {allowed} requests before 429");
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, string route, string address, string? subject)
    {
        var (method, path) = (route.Split(' ')[0], route.Split(' ')[1]
            .Replace("{work}", Guid.NewGuid().ToString()).Replace("{room}", Guid.NewGuid().ToString()));
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add("X-Forwarded-For", address);
        if (subject is not null)
            request.Headers.Add(HeaderSubject.Header, subject);
        return client.SendAsync(request);
    }

    /// <summary>
    /// Delivery, storage and processing off, so each route answers early. Requests arrive from loopback (a trusted
    /// proxy by default), so X-Forwarded-For sets the client address.
    /// </summary>
    private static AyrportApiFactory Factory() => new(new()
    {
        ["WorkDelivery:Enabled"] = "false",
        ["Storage:Mode"] = "disabled",
        ["Processing:Mode"] = "disabled",
    }, configure: builder => builder.ConfigureTestServices(services =>
    {
        services.AddSingleton<IStartupFilter, LoopbackPeer>();
        services.AddAuthentication(options =>
            {
                options.DefaultScheme = HeaderSubject.SchemeName;
                options.DefaultAuthenticateScheme = HeaderSubject.SchemeName;
                options.DefaultChallengeScheme = HeaderSubject.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, HeaderSubject>(HeaderSubject.SchemeName, _ => { });
    }));

    private sealed class LoopbackPeer : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    /// <summary>Signs a request in as the subject in its <see cref="Header"/>, or leaves it anonymous.</summary>
    private sealed class HeaderSubject(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "HeaderSubject";
        public const string Header = "X-Test-Subject";

        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[Header].ToString() is not { Length: > 0 } subject) return AuthenticateResult.NoResult();
            await TestAuthentication.ReadTokenAsync(Context, subject);
            return AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)], SchemeName)), SchemeName));
        }
    }
}
