using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ayrport.Application.Delivery;

namespace Ayrport.Tests.TestSupport;

/// <summary>A start as the app's player gets it, and what a browser then does at the work's own address.</summary>
public sealed record LaunchedWork(Guid LaunchId, Guid? ReleaseId, string Clean, string Address, string Origin, DateTimeOffset ExpiresAt, string Entry,
    string? Chapter, long Bytes, bool CanSave, LaunchedPreview? Preview, JsonElement Contents)
{
    public string Ticket => new Uri(Address).Fragment[1..];

    public static Task<HttpResponseMessage> AskAsync(HttpClient app, Guid work, object? body = null) =>
        app.PostAsJsonAsync($"/api/works/{work}/launch", body ?? new { });

    public static async Task<LaunchedWork> StartAsync(HttpClient app, Guid work, object? body = null)
    {
        using var response = await AskAsync(app, work, body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoStore);
        var launch = (await response.Content.ReadFromJsonAsync<LaunchedWork>())!;
        Assert.Contains($"://g-l{launch.LaunchId:N}.", launch.Origin);
        AssertAddress(launch.Origin, launch.Address);
        return launch;
    }

    /// <summary>Ayrport's page at the start's own address, in a folder that nobody can guess.</summary>
    public static void AssertAddress(string origin, string address) =>
        Assert.Matches("^" + Regex.Escape(origin) + "/__ayr/[A-Za-z0-9_-]{43}/open#[A-Za-z0-9_-]{43}$", address);

    /// <summary>Trades the ticket, as the first page does.</summary>
    public Task<HttpResponseMessage> RedeemAsync(HttpClient frame) => frame.PostAsJsonAsync(Origin + "/__ayr/any/session", new { Ticket });

    /// <summary>Trades the ticket for the session's cookie.</summary>
    public async Task<string> OpenAsync(HttpClient frame)
    {
        using var response = await RedeemAsync(frame);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return Assert.Single(response.Headers.GetValues("Set-Cookie")).Split(';')[0];
    }

    public Task<HttpResponseMessage> SendAsync(HttpClient frame, string path, string? cookie, HttpMethod? method = null,
        params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, $"{Origin}/{path}");
        if (cookie is not null) request.Headers.Add("Cookie", cookie);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return frame.SendAsync(request);
    }

    public async Task<HttpStatusCode> StatusAsync(HttpClient frame, string path, string? cookie)
    {
        using var response = await SendAsync(frame, path, cookie);
        return response.StatusCode;
    }

    /// <summary>The text of a file that has to be there.</summary>
    public async Task<string> ReadAsync(HttpClient frame, string path, string cookie)
    {
        using var response = await SendAsync(frame, path, cookie);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }
}
