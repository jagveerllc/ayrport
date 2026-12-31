using System.Text;
using Ayrport.Api.Startup;
using Ayrport.Application.Works;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Contracts.Formats;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Accounts;
using MediatR;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// What other sites and search engines read of the app's public pages. The web server puts the elements of
/// <c>/api/pages/...</c> into the page it sends for a title, a collection or a profile, because those readers don't run the app.
/// </summary>
public static class PageEndpoints
{
    /// <summary>
    /// Every page of the app but those that start a work, which cost their creator traffic, and a person's own.
    /// </summary>
    private const string Robots =
        """
        User-agent: *
        Disallow: /explore
        Disallow: /artifacts/*/open
        Disallow: /u/*/*/open
        Disallow: /me/
        Disallow: /settings/
        Disallow: /shares
        Disallow: /signin
        Disallow: /w/

        """;

    public static void Map(WebApplication app)
    {
        var name = app.Services.GetRequiredService<InstanceConfiguration>().Instance.Name ?? "Ayrport";
        var pages = app.MapGroup("/api/pages").LimitPages();
        pages.MapGet("/titles/{id:guid}", async (Guid id, HttpContext http, AppInstance site, IMediator mediator, CancellationToken ct) =>
            Head(http, await mediator.Send(new GetTitleHeadQuery(id), ct), name, site));
        pages.MapGet("/titles/{id:guid}/preview", async (Guid id, HttpContext http, AppInstance site, IMediator mediator, CancellationToken ct) =>
            Preview(http, await mediator.Send(new GetTitlePreviewQuery(id), ct), site));
        // The same two for the address on its maker's page.
        pages.MapGet("/makers/{handle}/{slug}", async (string handle, string slug, HttpContext http, AppInstance site, IMediator mediator,
            CancellationToken ct) => Head(http, await mediator.Send(new FindTitleQuery(handle, slug), ct) is { } id
                ? await mediator.Send(new GetTitleHeadQuery(id), ct) : null, name, site));
        pages.MapGet("/makers/{handle}/{slug}/preview", async (string handle, string slug, HttpContext http, AppInstance site,
            IMediator mediator, CancellationToken ct) => Preview(http, await mediator.Send(new FindTitleQuery(handle, slug), ct) is { } id
                ? await mediator.Send(new GetTitlePreviewQuery(id), ct) : null, site));
        pages.MapGet("/collections/{id:guid}", async (Guid id, HttpContext http, IMediator mediator,
            CancellationToken ct) => Head(http, await mediator.Send(new GetCollectionHeadQuery(id), ct), name));
        pages.MapGet("/jams/{id:guid}", async (Guid id, HttpContext http, IMediator mediator, CancellationToken ct) =>
            Head(http, await mediator.Send(new GetJamHeadQuery(id), ct), name));
        pages.MapGet("/profiles/{handle}", async (string handle, HttpContext http, IMediator mediator, CancellationToken ct) =>
            Head(http, await mediator.Send(new GetProfileHeadQuery(handle), ct), name));
        // Each reader's browser asks for this one itself, so it counts by address.
        app.MapGet("/api/pages/titles/{id:guid}/card", async (Guid id, HttpContext http, AppInstance site,
                IMediator mediator, CancellationToken ct) =>
            TitleCard.Show(http, site, name, await mediator.Send(new GetPublicTitleQuery(id), ct)))
            .LimitCatalog();

        app.MapGet("/robots.txt", (AppInstance site, InstanceConfiguration instance) => Results.Text(
            instance.Enabled("publicAccess") && instance.Enabled("discovery")
                ? $"{Robots}\nSitemap: {site.PublicUrl}/sitemap.xml\n" : SearchFiles.RobotsForNone));
        // Reading every title for each request would be the most expensive thing a stranger can ask for.
        // So there is one answer for everybody, whatever they add to the address, and it goes on when who asked first leaves.
        app.MapGet("/sitemap.xml", async (IMediator mediator) =>
                Results.Text(await mediator.Send(new GetSitemapQuery(), CancellationToken.None), "application/xml", Encoding.UTF8))
            .CacheOutput(policy => policy.Expire(TimeSpan.FromMinutes(10)).SetVaryByQuery([]).SetVaryByHost(false)).LimitPages();
    }

    private static IResult Preview(HttpContext http, PublicTitlePreview? preview, AppInstance site)
    {
        if (preview is null) return ApiProblems.NotFound();
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["X-Robots-Tag"] = "noindex";
        return Results.Text(PublicTitleHtml.Body(preview, site), "text/html", Encoding.UTF8);
    }

    private static IResult Head(HttpContext http, PageHead? head, string app, AppInstance? site = null)
    {
        if (head is null) return ApiProblems.NotFound();
        // Elements for another page, never a page of their own.
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        http.Response.Headers.CacheControl = "no-store";
        var data = head is { Listed: true, Title: { } title } && site is not null
            ? PublicTitleHtml.StructuredData(title, site) : "";
        return Results.Text(head.Page.HeadTags(app) + data + (head.Listed ? "" : "<meta name=\"robots\" content=\"noindex\">\n"),
            "text/html", Encoding.UTF8);
    }
}
