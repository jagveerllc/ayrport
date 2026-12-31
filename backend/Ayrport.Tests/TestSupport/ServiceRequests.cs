using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Ayrport.Tests.TestSupport;

/// <summary>What a running work asks for, as the app's player sends it.</summary>
public static class ServiceRequests
{
    /// <summary>The result of the request, which has to be done.</summary>
    /// <param name="release">The version that runs. Null for the active one.</param>
    /// <param name="test">Its maker tries this version.</param>
    public static async Task<JsonElement> AskAsync(this HttpClient client, Guid work, string service, object? with = null,
        Guid? release = null, bool test = false)
    {
        var (result, error) = await client.RequestAsync(work, Body(service, with), release, test);
        Assert.True(error is null, $"{service}: {error}");
        return result!.Value;
    }

    /// <summary>The code of the error that the request gets.</summary>
    public static async Task<string> RefusedAsync(this HttpClient client, Guid work, string service, object? with = null,
        Guid? release = null, bool test = false)
    {
        var (result, error) = await client.RequestAsync(work, Body(service, with), release, test);
        Assert.True(error is not null, $"{service}: {result}");
        return error;
    }

    /// <summary>The answer to a request as JSON text: its result, or the code of its error.</summary>
    public static async Task<(JsonElement? Result, string? Error)> RequestAsync(this HttpClient client, Guid work, string json,
        Guid? release = null, bool test = false)
    {
        using var body = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(
            $"/api/works/{work}/services?test={(test ? "true" : "false")}{(release is null ? "" : $"&release={release}")}", body);
        if (response.StatusCode == HttpStatusCode.Unauthorized) return (null, "401");
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
        return response.IsSuccessStatusCode ? (answer.GetProperty("result"), null) : (null, answer.GetProperty("code").GetString()!);
    }

    private static string Body(string service, object? with) => JsonSerializer.Serialize(new { service, with = with ?? new { } });
}
