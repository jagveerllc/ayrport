using System.Net;
using System.Text;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Runtime.Accounts;

namespace Ayrport.Tests.TestSupport;

/// <summary>Accounts' service API as a test answers it, behind the real transport.</summary>
public sealed class StubAccounts(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler, IServiceTokens
{
    public const string ApiUrl = "https://accounts-api.example.test/";
    public static readonly AppInstance App = new("ayrport", "https://app.example.test");

    public AccountsTransport Transport =>
        new(() => new HttpClient(this, disposeHandler: false), ApiUrl, this, TimeSpan.FromSeconds(10), TimeProvider.System);

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>What an answer waits for.</summary>
    public Func<HttpRequestMessage, Task>? Before { get; init; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Before is { } before) await before(request).WaitAsync(ct);
        return reply(request);
    }

    public Task<string> GetTokenAsync(CancellationToken cancellationToken) => Task.FromResult("service-token");

    public void Invalidate(string token) { }
}
