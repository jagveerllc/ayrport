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

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromResult(reply(request));

    public Task<string> GetTokenAsync(CancellationToken cancellationToken) => Task.FromResult("service-token");

    public void Invalidate(string token) { }
}
