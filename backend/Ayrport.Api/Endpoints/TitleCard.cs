using System.Net;
using System.Security.Cryptography;
using System.Text;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Jagveer.Platform.Runtime.Accounts;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// A public title as a small page that any site may frame: its picture, name and text, and a link that opens it here.
/// A game itself never runs inside another site, because only the app may frame one. The page has no script and asks
/// for nothing but the picture, so there is nothing on it to trick somebody into clicking.
/// </summary>
internal static class TitleCard
{
    private const string Style =
        """
        :root{color-scheme:light dark;--back:#fff;--line:#c3cddd;--text:#121926;--quiet:#414e64}
        @media(prefers-color-scheme:dark){:root{--back:#0d1219;--line:#2a323e;--text:#e6ebf2;--quiet:#a9b4c4}}
        *{box-sizing:border-box;margin:0}
        body{height:100vh;min-height:160px;display:flex;overflow:hidden;background:var(--back);color:var(--text);
          border:1px solid var(--line);font:14px/1.45 system-ui,sans-serif}
        img{width:40%;object-fit:cover}
        main{flex:1;min-width:0;display:flex;flex-direction:column;align-items:flex-start;gap:4px;padding:16px}
        h1{flex:none;font-size:18px;line-height:1.25}
        h1,p{max-width:100%;display:-webkit-box;-webkit-box-orient:vertical;-webkit-line-clamp:2;overflow:hidden;
          overflow-wrap:anywhere}
        p{color:var(--quiet)}
        a{flex:none;margin-top:auto;padding:8px 14px;border-radius:8px;background:var(--text);color:var(--back);font-weight:600;
          text-decoration:none}
        a:hover{text-decoration:underline}
        a:focus-visible{outline:2px solid var(--text);outline-offset:2px}
        """;

    private static readonly string Policy =
        $"default-src 'none'; img-src 'self'; style-src 'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Style)))}'; " +
        "base-uri 'none'; form-action 'none'; frame-ancestors *";

    /// <param name="work">Null for a title that isn't open to everyone, which looks like one that never was.</param>
    public static IResult Show(HttpContext http, AppInstance site, string app, WorkCard? work)
    {
        var headers = http.Response.Headers;
        headers.ContentSecurityPolicy = Policy;
        headers.XContentTypeOptions = "nosniff";
        headers["X-Robots-Tag"] = "noindex";
        // As long as its picture: a site with many readers doesn't ask again for each, and a hidden title is soon gone.
        headers.CacheControl = "public, max-age=300";
        var status = work is null ? StatusCodes.Status404NotFound : StatusCodes.Status200OK;
        return Results.Text(work is null ? Page(app, "", "This isn’t available any more", "", site.PublicUrl, $"Open {app}")
            : Page(app, Picture(work), work.Title, work.RemixCredit ?? (work.Description is { Length: > 0 } text ? text : work.Excerpt ?? ""),
                PageAddresses.Title(site, work), $"{Verb(work)} on {app}"), "text/html", Encoding.UTF8, status);
    }

    private static string Page(string app, string picture, string title, string text, string address, string link) =>
        $"""
        <!doctype html><html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width,initial-scale=1">
        <title>{Html(title)} · {Html(app)}</title><style>{Style}</style></head><body>{picture}<main>
        <h1 dir="auto">{Html(title)}</h1><p dir="auto">{Html(text)}</p>
        <a href="{Html(address)}" target="_blank" rel="noopener">{Html(link)}</a>
        </main></body></html>
        """;

    private static string Picture(WorkCard work) =>
        work.CoverUrl is { } path ? $"""<img src="{Html(path)}" alt="{Html(work.Alt ?? "")}">""" : "";

    private static string Verb(WorkCard work) => work.Artifact is { Action: { Length: > 0 } action }
        ? char.ToUpperInvariant(action[0]) + action[1..] : work.Kind switch
    {
        PublicationKinds.Story or PublicationKinds.Poem => "Read",
        PublicationKinds.Image => "View",
        PublicationKinds.Track => "Listen",
        _ => "Play"
    };

    private static string Html(string text) => WebUtility.HtmlEncode(text);
}
