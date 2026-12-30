using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Startup;
using Ayrport.Application.Publishing;
using Ayrport.Application.Access;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Outbound;
using Jagveer.Platform.Runtime.SignIn;
using Jagveer.Platform.Runtime.Tools;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ayrport.Api.Mcp;

/// <summary><c>/mcp</c>: the tools for assistants that people connect, and for API keys (docs/agents.md).</summary>
internal static class ConnectorServer
{
    internal static void AddAyrportMcp(this IServiceCollection services, IConfiguration configuration, InstanceConfiguration instance)
    {
        services.AddOptions<AssistantOptions>().Bind(configuration.GetSection(AssistantOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<AssistantOptions>, AssistantOptionsValidator>();
        services.AddOutbound(configuration).AddSingleton<ChatFiles>();
        var publishing = instance.Enabled("publishing");
        var delivery = instance.Enabled("delivery");
        var acceptsFiles = publishing && instance.Enabled("processing");
        // The same check on a call from a tool list that an assistant kept.
        bool Available(AgentGrant grant, string name, IServiceProvider? services)
        {
            if (services is null) return false;
            var catalog = services.GetRequiredService<CatalogOptions>();
            return Allowed(grant, name) && name switch
            {
                "ayrport_catalog" => catalog.Enabled(PublicationKinds.Game) && instance.Enabled("discovery") && delivery,
                "ayrport_play" => catalog.Enabled(PublicationKinds.Game) && delivery,
                "ayrport_create_project" or "ayrport_read_project" or "ayrport_save_project" or "ayrport_prepare_preview" =>
                    MayEditProject(grant, services),
                "ayrport_save_artifact" or "ayrport_save_artwork" => catalog.Enabled(PublicationKinds.Game) && acceptsFiles,
                "ayrport_edit_artwork" => publishing && catalog.Enabled(PublicationKinds.Game),
                "ayrport_edit_scoring" => publishing && catalog.Enabled(PublicationKinds.Game),
                "ayrport_edit_title" or "ayrport_edit_release" or "ayrport_read_version" or "ayrport_publish" => publishing,
                _ => true
            };
        }
        services.AddHttpContextAccessor();
        services.AddServerInfo("Ayrport", instance).AddMcpServer()
            .WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateless)
            .WithTools<ConnectorTools>().WithResources<GamesResource>().WithRequestFilters(filters =>
            {
                filters.AddListToolsFilter(next => async (context, ct) =>
                {
                    var grant = Grant(context.Services);
                    var response = await next(context, ct);
                    var tools = response.Tools.Where(t => Available(grant, t.Name, context.Services));
                    if (grant.IsApiKey) tools = tools.Select(WithoutOAuth);
                    return new ListToolsResult { Tools = tools.ToList() };
                });
                filters.AddCallToolFilter(next => (context, ct) =>
                {
                    if (context.Params is not { } call || !Available(Grant(context.Services), call.Name, context.Services))
                        return ValueTask.FromResult(Refused("This tool is unavailable to this connection."));
                    var sent = JsonSerializer.SerializeToNode(call.Arguments ?? new Dictionary<string, JsonElement>())!;
                    DropNulls(sent);
                    call.Arguments = sent.Deserialize<Dictionary<string, JsonElement>>();
                    return context.MatchedPrimitive is McpServerTool { ProtocolTool.InputSchema: var schema } &&
                        ToolSchema.FindError(JsonSerializer.SerializeToElement(sent), schema) is { } problems
                            ? ValueTask.FromResult(Refused(problems)) : next(context, ct);
                });
            });
        services.PostConfigure<McpServerOptions>(server =>
        {
            foreach (var tool in server.ToolCollection ?? []) tool.ProtocolTool.InputSchema = WithoutNull(tool.ProtocolTool.InputSchema);
        });
    }

    internal static void MapAyrportMcp(this WebApplication app)
    {
        var instance = app.Services.GetRequiredService<InstanceConfiguration>();
        if (!instance.Enabled("mcp")) return;
        app.MapMcp("/mcp").ForAgents().LimitCatalog()
            .WithMetadata(new RequestSizeLimitAttribute(4 * 1024 * 1024));
        if (app.Services.GetRequiredService<CatalogOptions>().Enabled("game") &&
            instance.Enabled("publishing") && instance.Enabled("processing"))
            app.MapConnectorUploads();
    }

    internal static CallToolResult Refused(string why) => new() { IsError = true, Content = [new TextContentBlock { Text = why }] };

    /// <summary>
    /// What may be null becomes what may be left out. OpenAI's form refuses the field of a file that may be null, and with it the
    /// whole app. An assistant that sends null all the same has it dropped from its call.
    /// </summary>
    private static JsonElement WithoutNull(JsonElement schema)
    {
        var plain = JsonNode.Parse(schema.GetRawText())!;
        DropNulls(plain);
        OneType(plain);
        return JsonSerializer.SerializeToElement(plain);

        static void OneType(JsonNode? node)
        {
            if (node is not JsonObject part) return;
            if (part["type"] is JsonArray types && types.Where(type => (string?)type != "null").ToList() is [{ } only]) part["type"] = only.DeepClone();
            foreach (var (_, inner) in part.ToList()) OneType(inner);
        }
    }

    private static void DropNulls(JsonNode? node)
    {
        if (node is JsonArray list)
            foreach (var item in list) DropNulls(item);
        if (node is not JsonObject values) return;
        foreach (var (name, value) in values.ToList())
            if (value is null) values.Remove(name);
            else DropNulls(value);
    }

    // OAuth clients need the scopes in _meta. Don't advertise OAuth to key clients or mutate
    // the shared SDK descriptors used for future requests.
    private static Tool WithoutOAuth(Tool tool)
    {
        var meta = tool.Meta?.DeepClone().AsObject();
        meta?.Remove("securitySchemes");
        return new Tool
        {
            Name = tool.Name, Title = tool.Title, Description = tool.Description, InputSchema = tool.InputSchema,
            OutputSchema = tool.OutputSchema, Annotations = tool.Annotations, Icons = tool.Icons, Meta = meta
        };
    }

    private static AgentGrant Grant(IServiceProvider? services) =>
        services?.GetRequiredService<IHttpContextAccessor>().HttpContext is { } http && AgentGrant.Of(http.User) is { } grant
            ? grant
            : throw new McpException("Sign in to Ayrport.");

    internal static bool MayEditProject(AgentGrant grant, IServiceProvider services) =>
        grant.Editor && grant.CanWrite && grant.Scopes.Contains(AgentScopes.Project) &&
        WebSettings.Read(services).ArtifactStudioEnabled &&
        services.GetRequiredService<FoundingCatalogOptions>().Allows(grant.Subject, grant.WorkspaceId,
            services.GetRequiredService<IHttpContextAccessor>().HttpContext?.User.AgentId());

    // The grant is checked on each request, independently of a client's cached tool list.
    internal static bool Allowed(AgentGrant grant, string name) => name switch
    {
        "ayrport_context" or "ayrport_catalog" or "ayrport_play" => true,
        "ayrport_titles" or "ayrport_title" or "ayrport_stats" or "ayrport_upload_status" => grant.Editor,
        "ayrport_create_project" or "ayrport_read_project" or "ayrport_save_project" or "ayrport_prepare_preview" =>
            grant.Editor && grant.CanWrite && grant.Scopes.Contains(AgentScopes.Project),
        "ayrport_save_artifact"
            or "ayrport_save_artwork" or "ayrport_edit_artwork" or "ayrport_edit_scoring" or "ayrport_edit_title" or "ayrport_edit_release"
            // What is in a title's versions is for those who make them, so this asks for more than the other tools that read.
            or "ayrport_read_version" => grant.CanWrite,
        "ayrport_publish" or "ayrport_unpublish" => grant.CanPublish,
        _ => false
    };
}
