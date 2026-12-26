using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Ayrport.Application.Workspaces;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Ayrport.Tests.TestSupport;

/// <summary>
/// Signs every request of a test host in as one chosen subject, or as nobody, in place of an access token.
/// </summary>
public static class TestAuthentication
{
    public const string SchemeName = "TestSubject";

    /// <summary>
    /// Authenticates as <paramref name="subject"/>; null leaves every request anonymous. <paramref name="claims"/> are
    /// added as they are, for example <c>("email", "ada@example.com"), ("email_verified", "true")</c>.
    /// </summary>
    public static IWebHostBuilder UseTestSubject(this IWebHostBuilder builder, string? subject,
        params (string Type, string Value)[] claims) =>
        builder.ConfigureTestServices(services => services
            .AddAuthentication(options =>
            {
                options.DefaultScheme = SchemeName;
                options.DefaultAuthenticateScheme = SchemeName;
                options.DefaultChallengeScheme = SchemeName;
            })
            .AddScheme<TestSubjectOptions, TestSubjectHandler>(SchemeName, options =>
            {
                options.Subject = subject;
                options.Claims = claims;
            }));

    /// <summary>
    /// Gives a request what the shared packages read from an access token once they trust it: they refuse people whose token has
    /// no list of workspaces yet, and delete keys for workspaces that aren't in it. The hosts of these tests sign people in without a
    /// token.
    /// </summary>
    public static async Task ReadTokenAsync(HttpContext request, string subject)
    {
        const string bearer = JwtBearerDefaults.AuthenticationScheme;
        var options = request.RequestServices.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(bearer);
        var workspaces = from w in await request.RequestServices.GetRequiredService<IWorkspaceDirectory>().ListAsync(subject)
                         select new { w.Id, w.Slug, w.Name, Kind = w.Kind.ToLowerInvariant(), Role = w.Role.ToLowerInvariant(), V = 1, Products = new { } };
        var claims = new { sub = subject, typ = "Bearer", azp = "ayrport", iat = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), workspaces };
        await options.Events.TokenValidated(new TokenValidatedContext(request, new AuthenticationScheme(bearer, null, typeof(JwtBearerHandler)), options)
        {
            SecurityToken = new JsonWebToken("{}", JsonSerializer.Serialize(claims, JsonSerializerOptions.Web))
        });
    }

    public sealed class TestSubjectOptions : AuthenticationSchemeOptions
    {
        public string? Subject { get; set; }
        public (string Type, string Value)[] Claims { get; set; } = [];
    }

    private sealed class TestSubjectHandler(
        IOptionsMonitor<TestSubjectOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<TestSubjectOptions>(options, logger, encoder)
    {
        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Options.Subject is not { } subject) return AuthenticateResult.NoResult();
            await TestProfiles.SignInAsync(Context.RequestServices, subject);
            await ReadTokenAsync(Context, subject);
            return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(
                new ClaimsIdentity([new Claim("sub", subject), ..Options.Claims.Select(c => new Claim(c.Type, c.Value))],
                    SchemeName)), SchemeName));
        }
    }
}
