using System.Text.Json.Nodes;
using Ayrport.Api.Auth;
using Jagveer.Platform.Runtime.Accounts;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ayrport.Api.Mcp;

[McpServerResourceType]
public sealed class GamesResource(AppInstance app, IHttpContextAccessor accessor)
{
    internal const string Uri = "ui://ayrport/games.html";
    private const string Mime = "text/html;profile=mcp-app";

    [McpServerResource(UriTemplate = Uri, Name = "ayrport_games", Title = "Ayrport", MimeType = Mime)]
    public TextResourceContents Games()
    {
        if (accessor.HttpContext is not { } http || AgentGrant.Of(http.User) is null)
            throw new McpException("An Ayrport connection is required.");
        using var stream = typeof(GamesResource).Assembly.GetManifestResourceStream("Ayrport.Api.Mcp.Games.html")!;
        using var reader = new StreamReader(stream);
        return new TextResourceContents
        {
            Uri = Uri,
            MimeType = Mime,
            Text = reader.ReadToEnd().Replace("__APP_ORIGIN__", app.PublicUrl, StringComparison.Ordinal),
            Meta = new JsonObject
            {
                ["ui"] = new JsonObject
                {
                    ["domain"] = app.PublicUrl,
                    // Its file box sends to the upload link.
                    ["csp"] = new JsonObject { ["connectDomains"] = new JsonArray(app.PublicUrl), ["resourceDomains"] = new JsonArray() },
                },
                ["openai/widgetDomain"] = app.PublicUrl,
                ["openai/widgetCSP"] = new JsonObject { ["connect_domains"] = new JsonArray(app.PublicUrl), ["resource_domains"] = new JsonArray() },
                ["openai/widgetDescription"] = "Find titles, see what was saved, and add files to a private draft.",
            },
        };
    }
}
