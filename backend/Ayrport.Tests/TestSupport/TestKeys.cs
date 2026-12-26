using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Jagveer.Platform.Runtime.Keys;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Ayrport.Tests.TestSupport;

/// <summary>API keys, made as the page makes them.</summary>
internal static class TestKeys
{
    /// <summary>Where a workspace's keys are. The page has the workspace's address, and tests its ID.</summary>
    public static async Task<string> PathAsync(HttpClient person, string workspaceId)
    {
        var mine = await person.GetFromJsonAsync<JsonElement[]>("/api/workspaces");
        var slug = mine!.Single(w => w.GetProperty("id").GetString() == workspaceId).GetProperty("slug").GetString();
        return $"/api/workspaces/{slug}/api-keys";
    }

    /// <summary>A key of this person's. It may only read unless told otherwise.</summary>
    public static async Task<MadeApiKey> MakeAsync(HttpClient person, string workspaceId, params string[] scopes)
    {
        var wish = new NewApiKey("Test", scopes is [] ? null : scopes, null);
        using var response = await person.PostAsJsonAsync(await PathAsync(person, workspaceId), wish);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MadeApiKey>())!;
    }

    public static HttpClient ClientFor(this WebApplicationFactory<Program> host, MadeApiKey key) => host.ClientFor(key.Secret);

    public static HttpClient ClientFor(this WebApplicationFactory<Program> host, string secret)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", secret);
        return client;
    }
}
