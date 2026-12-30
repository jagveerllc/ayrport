using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml;
using Ayrport.Application.Publishing;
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
            ["@type"] = (work.Artifact?.Action, work.Kind) switch
            {
                ("play", _) or (null, PublicationKinds.Game) => "VideoGame",
                ("view", _) or (null, PublicationKinds.Image) => "VisualArtwork",
                ("listen", _) when work.Artifact!.Categories.Contains("music") => "MusicRecording",
                ("listen", _) => "AudioObject",
                ("watch", _) => "VideoObject",
                (null, PublicationKinds.Track) => "MusicRecording",
                _ => "CreativeWork"
            },
            ["name"] = work.Title,
            ["url"] = PageAddresses.Title(site, work),
            ["description"] = Summary(work)
        };
        if (schema["@type"] is "VideoGame") schema["gamePlatform"] = "Web browser";
        if (work.Artifact?.Categories is { Count: > 0 } categories) schema["keywords"] = categories;
        if (work.Kind == PublicationKinds.Story) schema["genre"] = "Story";
        if (work.Kind == PublicationKinds.Poem) schema["genre"] = "Poetry";
        if (work.Kind == PublicationKinds.Track && work.DurationSeconds is > 0)
            schema["duration"] = XmlConvert.ToString(TimeSpan.FromSeconds(work.DurationSeconds.Value));
        if (work.Language is { Length: > 0 } language) schema["inLanguage"] = language;
        if (work.Author is { Length: > 0 } author) schema["author"] = new Dictionary<string, string>
            { ["@type"] = "Person", ["name"] = author };
        if (work.RemixCredit is { } credit) schema["creditText"] = credit;
        if (work.PublishedAt is { } published) schema["datePublished"] = published;
        if (work.CoverUrl is { } path) schema["image"] = site.PublicUrl + path;
        // Default JSON encoding escapes angle brackets, including a literal closing script tag.
        return "<script type=\"application/ld+json\">" + JsonSerializer.Serialize(schema) + "</script>\n";
    }

    public static string Body(PublicTitlePreview preview, AppInstance site)
    {
        var work = preview.Title;
        var kind = work.Artifact is not null ? "Artifacts" : work.Kind switch
        {
            PublicationKinds.Game => "Games",
            PublicationKinds.Story => "Stories",
            PublicationKinds.Track => "Music",
            PublicationKinds.Poem => "Poetry",
            _ => "Graphics"
        };
        var html = new StringBuilder("<main class=\"public-title-preview\">");
        html.Append("<a href=\"/").Append(work.Artifact is not null ? "artifacts" : PublicationKinds.PagePath(work.Kind)).Append("\">").Append(kind).Append("</a>");
        html.Append("<h1 dir=\"auto\">").Append(Html(work.Title)).Append("</h1>");
        if (work.Author is { Length: > 0 } author)
            html.Append("<p dir=\"auto\">").Append(Html(author)).Append("</p>");
        if (work.RemixCredit is { } credit)
            html.Append("<p dir=\"auto\">").Append(Html(credit)).Append("</p>");
        html.Append("<p dir=\"auto\">").Append(Html(Summary(work))).Append("</p>");
        if (work.CoverUrl is { } cover) Picture(cover, work.Alt ?? "");
        if (!string.IsNullOrWhiteSpace(preview.Controls))
            html.Append("<h2>Controls</h2><p dir=\"auto\">").Append(Html(preview.Controls)).Append("</p>");
        foreach (var picture in preview.Pictures) Picture(picture.Url, picture.Alt);
        if (preview.Related.Count > 0)
        {
            html.Append("<h2>More in ").Append(kind).Append("</h2><ul>");
            foreach (var other in preview.Related)
                html.Append("<li><a dir=\"auto\" href=\"").Append(Html(PageAddresses.Title(site, other)))
                    .Append("\">").Append(Html(other.Title)).Append("</a></li>");
            html.Append("</ul>");
        }
        return html.Append("</main>").ToString();

        void Picture(string path, string alt) => html.Append("<img loading=\"lazy\" width=\"600\" src=\"")
            .Append(Html(path)).Append("\" alt=\"").Append(Html(alt)).Append("\">");
    }

    private static string Summary(WorkCard work) => work.Description is { Length: > 0 } text ? text : work.Excerpt ?? "";
    private static string Html(string text) => WebUtility.HtmlEncode(text);
}
