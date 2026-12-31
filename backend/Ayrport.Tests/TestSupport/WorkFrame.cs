using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Ayrport.Tests.TestSupport;

/// <summary>The frame of a launch, as a browser goes on with it: it trades the ticket for the cookie and asks for files.</summary>
public sealed class WorkFrame
{
    private readonly HttpClient client;
    private readonly string origin;
    private readonly string cookie;

    private WorkFrame(HttpClient client, string origin, string cookie) =>
        (this.client, this.origin, this.cookie) = (client, origin, cookie);

    /// <param name="launch">The answer to <c>POST /api/works/{id}/launch</c>.</param>
    public static async Task<WorkFrame> OpenAsync(HttpClient client, JsonElement launch)
    {
        var origin = launch.GetProperty("origin").GetString()!;
        var ticket = Uri.UnescapeDataString(new Uri(launch.GetProperty("address").GetString()!).Fragment[1..]);
        using var session = await client.PostAsJsonAsync(origin + "/__ayr/session", new { ticket });
        Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);
        return new(client, origin, Assert.Single(session.Headers.GetValues("Set-Cookie")).Split(';')[0]);
    }

    public async Task<HttpResponseMessage> GetAsync(string path, RangeHeaderValue? range = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{origin}/{path}");
        request.Headers.Add("Cookie", cookie);
        request.Headers.Range = range;
        return await client.SendAsync(request);
    }

    /// <summary>What this file has, which the launch has to be allowed to load.</summary>
    public async Task<string> ReadAsync(string path)
    {
        using var file = await GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        return await file.Content.ReadAsStringAsync();
    }
}
