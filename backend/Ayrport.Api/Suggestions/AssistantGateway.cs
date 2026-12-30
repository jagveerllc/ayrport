using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.Suggestions;

internal sealed record Capability(bool Enabled, string? Provider = null, string? Notice = null,
    string? Disclosure = null, long MaximumMicros = 0, int MaximumFiles = AssistantContract.MaximumFiles,
    int MaximumCharacters = AssistantContract.MaximumCharacters)
{
    public static readonly Capability Off = new(false);
}

internal sealed class SuggestionOptions
{
    public bool Enabled { get; init; }
    public string? Disclosure { get; init; }
    public string? Model { get; init; }
    public string? Provider { get; init; }
    public string? Endpoint { get; init; }
    public string? Token { get; init; }
    public string[] Workspaces { get; init; } = [];
    public long MaxCostMicros { get; init; }
    public ProviderLimit Installation { get; init; } = new();
    public ProviderLimit Workspace { get; init; } = new();
    public ProviderLimit Person { get; init; } = new();

    public Capability For(string workspace, ProviderBudget budget)
    {
        if (!Enabled || !Workspaces.Contains(workspace, StringComparer.Ordinal) ||
            !Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
            uri.AbsolutePath != "/runs" || Token is not { Length: >= 32 and <= 256 } ||
            Token.Any(c => c is <= ' ' or > '~') || string.IsNullOrWhiteSpace(Provider) ||
            string.IsNullOrWhiteSpace(Model) || string.IsNullOrWhiteSpace(Disclosure) ||
            !budget.Allows(MaxCostMicros) ||
            !Installation.Allows(AssistantContract.MaximumTokens) || !Workspace.Allows(AssistantContract.MaximumTokens) ||
            !Person.Allows(AssistantContract.MaximumTokens)) return Capability.Off;
        var notice = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Provider, Model, Endpoint, Disclosure, MaxCostMicros, protocol = "selected-text-v1"
        })));
        return new(true, $"{Provider} · {Model}", notice, Disclosure, MaxCostMicros);
    }
}

internal interface IAssistantGateway
{
    Task<BrokerReply?> ProposeAsync(BrokerRequest request, CancellationToken ct);
}

/// <summary>Only a pinned broker can receive a minimized snapshot. No redirects, tickets,
/// cookies, provider keys, project configuration, creator or workspace identifiers cross the boundary.</summary>
internal sealed class AssistantGateway(HttpClient client, SuggestionOptions options) : IAssistantGateway
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false, MaxDepth = 8, NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public async Task<BrokerReply?> ProposeAsync(BrokerRequest request, CancellationToken ct)
    {
        using var post = new HttpRequestMessage(HttpMethod.Post, options.Endpoint)
        {
            Content = JsonContent.Create(request, options: Wire)
        };
        post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
        using var response = await client.SendAsync(post, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.UnprocessableEntity) return null;
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentType?.MediaType != "application/json")
            throw new HttpRequestException("Assistant unavailable");
        await response.Content.LoadIntoBufferAsync(128 * 1024, ct);
        return await response.Content.ReadFromJsonAsync<BrokerReply>(Wire, ct);
    }
}
