using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Infrastructure.Database;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.TestSupport;

/// <summary>
/// A migrated temporary database, <see cref="TestAccounts"/>, and an API host per person signed in to them (separate
/// hosts, as separate replicas would be).
/// </summary>
public sealed class TeamPeople : IAsyncDisposable
{
    private readonly TemporaryDatabase database;
    private readonly List<IAsyncDisposable> hosts = [];
    private readonly Func<string, (string, string)[], WebApplicationFactory<Program>> host;

    private TeamPeople(TemporaryDatabase database,
        Func<string, (string, string)[], WebApplicationFactory<Program>>? host)
    {
        this.database = database;
        this.host = host ?? ((subject, claims) => new AyrportApiFactory(
            new() { ["ConnectionStrings:Database"] = database.ConnectionString },
            configure: builder => builder.UseTestSubject(subject, claims)));
    }

    public string ConnectionString => database.ConnectionString;

    /// <summary>The workspaces every host sees.</summary>
    public TestAccounts Accounts { get; } = new();

    /// <summary>
    /// <paramref name="host"/> builds a host for a subject and claims against <see cref="ConnectionString"/>;
    /// by default a <see cref="AyrportApiFactory"/> without the background workers.
    /// </summary>
    public static async Task<TeamPeople> CreateAsync(
        Func<string, string, (string, string)[], WebApplicationFactory<Program>>? host = null)
    {
        var server = PostgresFactAttribute.ServerConnectionString;
        var database = await TemporaryDatabase.CreateAsync(server);
        await using (var db = Open(database.ConnectionString))
            await db.Database.MigrateAsync();
        return new TeamPeople(database, host is null ? null : (subject, claims) =>
            host(database.ConnectionString, subject, claims));
    }

    /// <summary>A client signed in as <paramref name="subject"/>, with a verified email unless told otherwise.</summary>
    public HttpClient As(string subject, string? email = null, bool emailVerified = true, string? name = null) =>
        Host(subject, email, emailVerified, name).CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = false
        });

    /// <summary>A client whose every request is anonymous.</summary>
    public HttpClient Anonymous() =>
        Host(null!).CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, HandleCookies = false
        });

    public WebApplicationFactory<Program> Host(string subject, string? email = null, bool emailVerified = true,
        string? name = null)
    {
        var claims = new List<(string, string)>();
        if (email is not null)
        {
            claims.Add(("email", email));
            claims.Add(("email_verified", emailVerified ? "true" : "false"));
        }
        if (name is not null)
            claims.Add(("name", name));
        var factory = host(subject, claims.ToArray());
        if (factory is AyrportApiFactory api)
            api.Accounts = Accounts;
        hosts.Add(factory);
        return factory;
    }

    /// <summary>The services of a host that is already running.</summary>
    public IServiceProvider Services => ((WebApplicationFactory<Program>)hosts[0]).Services;

    public AyrportDbContext Db() => Open(database.ConnectionString);

    public static AyrportDbContext Open(string connection) =>
        new(new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(connection).Options);

    public async ValueTask DisposeAsync()
    {
        foreach (var factory in hosts)
            await factory.DisposeAsync();
        await database.DisposeAsync();
    }

    public static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    public static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {(int)status} {code}, got {(int)response.StatusCode}: {body}");
        Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }
}
