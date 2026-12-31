using System.Net;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Works;
using Jagveer.Platform.Runtime.Accounts;

namespace Ayrport.Api.Endpoints;

/// <summary>Static markup only. Keep publisher text out of attributes unless encoded and out of script source.</summary>
public static class PublicTitleHtml
{
    public static string StructuredData(WorkCard work, AppInstance site)
    {
        var schema = new Dictionary<string, object>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = work.Artifact?.Action switch
            {
                "play" => "VideoGame",
                "view" => "VisualArtwork",
                "listen" when work.Artifact.Categories.Contains("music") => "MusicRecording",
                "listen" => "AudioObject",
                "watch" => "VideoObject",
                _ => "CreativeWork"
            },
            ["name"] = work.Title,
            ["url"] = PageAddresses.Title(site, work.Id),
            ["description"] = work.Description
        };
        if (schema["@type"] is "VideoGame") schema["gamePlatform"] = "Web browser";
        if (work.Artifact?.Categories is { Count: > 0 } categories) schema["keywords"] = categories;
        if (work.RemixCredit is { } credit) schema["creditText"] = credit;
        if (work.PublishedAt is { } published) schema["datePublished"] = published;
        if (work.CoverUrl is { } path) schema["image"] = site.PublicUrl + path;
        // Default JSON encoding escapes angle brackets, including a literal closing script tag.
        return "<script type=\"application/ld+json\">" + JsonSerializer.Serialize(schema) + "</script>\n";
    }

    public static string Body(PublicTitlePreview preview, AppInstance site)
    {
        var work = preview.Title;
        var html = new StringBuilder("<main class=\"public-title-preview\"><a href=\"/artifacts\">Artifacts</a>");
        html.Append("<h1 dir=\"auto\">").Append(Html(work.Title)).Append("</h1>");
        if (work.RemixCredit is { } credit)
            html.Append("<p dir=\"auto\">").Append(Html(credit)).Append("</p>");
        html.Append("<p dir=\"auto\">").Append(Html(work.Description)).Append("</p>");
        if (work.CoverUrl is { } cover) Picture(cover, work.Alt ?? "");
        if (!string.IsNullOrWhiteSpace(preview.Controls))
            html.Append("<h2>Controls</h2><p dir=\"auto\">").Append(Html(preview.Controls)).Append("</p>");
        foreach (var picture in preview.Pictures) Picture(picture.Url, picture.Alt);
        if (preview.Related.Count > 0)
        {
            html.Append("<h2>More artifacts</h2><ul>");
            foreach (var other in preview.Related)
                html.Append("<li><a dir=\"auto\" href=\"").Append(Html(PageAddresses.Title(site, other.Id)))
                    .Append("\">").Append(Html(other.Title)).Append("</a></li>");
            html.Append("</ul>");
        }
        return html.Append("</main>").ToString();

        void Picture(string path, string alt) => html.Append("<img loading=\"lazy\" width=\"600\" src=\"")
            .Append(Html(path)).Append("\" alt=\"").Append(Html(alt)).Append("\">");
    }

    private static string Html(string text) => WebUtility.HtmlEncode(text);
}
