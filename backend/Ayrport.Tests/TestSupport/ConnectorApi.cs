using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Access;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Runtime.Outbound;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Ayrport.Tests.TestSupport;

/// <summary>Ayrport's API as an assistant reaches it that a person connected to a Team, and Accounts' word about them.</summary>
public sealed class ConnectorApi
{
    public const string Origin = "https://studio.example.test";
    public const string Resource = Origin + "/mcp";
    public const string Token = "jgmcp_fixture012345678901234567890123456789012345";
    public const string Subject = "studio-member";
    public const string Team = "ws_team";

    public string Scopes { get; set; } = "ayrport.read ayrport.write ayrport.publish offline_access";
    public string Role { get; set; } = "member";
    public string Workspace { get; set; } = Team;
    public bool Paid { get; set; } = true;

    /// <summary>How many titles the workspace may have.</summary>
    public int Titles { get; init; } = 20;

    /// <summary>What the person may do in the Team, asked on every check.</summary>
    public FakeMemberships Memberships { get; } = new FakeMemberships().With(Team, Subject, WorkspaceRole.Member);

    /// <summary>What answers where a chatbot keeps the files of a chat.</summary>
    public Func<HttpRequestMessage, HttpResponseMessage> Chat { get; set; } = _ => new(HttpStatusCode.NotFound);

    /// <summary>What Accounts says about the sale or the tips of a title, by its resource. Titles can be sold here once it is set.</summary>
    public Func<string, string, object>? Sale { get; init; }

    public bool SaleAnswers { get; set; } = true;

    /// <summary>What Accounts says about the connection when it is asked, which is on every request.</summary>
    private HttpResponseMessage Introspect(HttpRequestMessage request)
    {
        if (request.RequestUri!.AbsolutePath == "/v1/commerce/listings/status")
        {
            using var asked = JsonDocument.Parse(request.Content!.ReadAsStream());
            return !SaleAnswers ? new(HttpStatusCode.ServiceUnavailable)
                : new(HttpStatusCode.OK) { Content = JsonContent.Create(Sale!(asked.RootElement.GetProperty("resource").GetString()!, asked.RootElement.GetProperty("kind").GetString()!)) };
        }
        Assert.Equal("/v1/oauth/introspect", request.RequestUri!.AbsolutePath);
        return new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                active = true, sub = Subject, client_id = "fixture", connection_id = "con_test", aud = Resource,
                scope = Scopes, exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
                workspace = new
                {
                    id = Workspace, name = "Team", slug = "team", role = Role, kind = "team", v = 1,
                    products = new
                    {
                        ayrport = new
                        {
                            tier = Paid ? "pro" : "free", features = Paid ? new[] { "publish_games" } : [],
                            limits = new { games = Titles }, unlimited = Array.Empty<string>()
                        }
                    }
                }
            })
        };
    }

    /// <param name="connection">A database of the test's own. Without one, nothing that asks it can answer.</param>
    /// <param name="kinds">What the site takes: everything, unless given.</param>
    /// <param name="storage">Where files go, which turns on uploads and the real processor as a child process.</param>
    public AyrportApiFactory Server(string? connection = null, string? storage = null, params string[] kinds)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = connection ?? AyrportApiFactory.UnusedDatabase,
            ["Database:Migrate"] = connection == null ? "skip" : "startup",
            ["App:PublicUrl"] = Origin,
            ["Projects:Enabled"] = "true",
            ["Features:authoring"] = "true",
            ["Storage:Mode"] = storage == null ? "disabled" : "local",
            ["Storage:Root"] = storage,
            ["Commerce:CreatorSales"] = (Sale is not null).ToString(),
            ["Commerce:DeliveryCheckKey"] = Sale is null ? null : new string('k', 32),
            ["Processing:Mode"] = storage == null ? "disabled" : "local",
            ["Processing:ProcessorPath"] = storage == null ? null : Path.Combine(AppContext.BaseDirectory, "Ayrport.Processor.dll")
        };
        foreach (var (i, kind) in (kinds.Length > 0 ? kinds : ["game"]).Index()) settings[$"Catalog:EnabledKinds:{i}"] = kind;
        return new(settings, configure: builder => builder.ConfigureTestServices(services =>
        {
            var accounts = new StubAccounts(Introspect).Transport;
            services.AddSingleton(accounts).AddSingleton(new CommerceClient(accounts, "ayrport"));
            services.AddSingleton<IWorkspaceMemberships>(Memberships);
            services.AddSingleton<IWorkspaceEntitlements>(new FakeEntitlements().With(
                new(Team, true, DateTimeOffset.UtcNow.AddHours(1), Limits: new Dictionary<string, int?> { ["games"] = Titles })));
            services.AddSingleton<IWorkspaceDirectory>(new FakeWorkspaceDirectory().With(Team, "Team"));
            services.AddHttpClient(OutboundHttp.ClientName).ConfigurePrimaryHttpMessageHandler(() => new Answers(this));
        }));
    }

    public static async Task<McpClient> ConnectAsync(HttpClient http)
    {
        http.DefaultRequestHeaders.Authorization = new("Bearer", Token);
        return await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp") }, http),
            new McpClientOptions { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan });
    }

    public static async Task<JsonElement> CallAsync(McpClient client, string name, object args)
    {
        var (text, refused, answer) = await AskAsync(client, name, args);
        Assert.False(refused, text);
        // Assistants that read only text get the same answer there.
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(text[text.IndexOf('\n')..]), JsonNode.Parse(answer.GetRawText())), text);
        return answer;
    }

    /// <summary>Why the tool refused, as the assistant reads it.</summary>
    public static async Task<string> RefusalAsync(McpClient client, string name, object args)
    {
        var (text, refused, _) = await AskAsync(client, name, args);
        Assert.True(refused, text);
        return text;
    }

    private static async Task<(string Text, bool Refused, JsonElement Answer)> AskAsync(McpClient client, string name, object args)
    {
        var result = await client.CallToolAsync(name,
            JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args)));
        var text = string.Join("", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
        Assert.DoesNotContain(Token, text);
        Assert.DoesNotContain(Subject, text);
        Assert.DoesNotContain("ArchivePath", text, StringComparison.OrdinalIgnoreCase);
        return (text, result.IsError == true, result.StructuredContent ?? default);
    }

    private sealed class Answers(ConnectorApi api) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(api.Chat(request));
    }
}
