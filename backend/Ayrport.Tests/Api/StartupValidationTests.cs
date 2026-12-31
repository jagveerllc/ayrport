using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ayrport.Tests.Api;

/// <summary>
/// Each settings section is validated when the host starts (<c>ValidateOnStart</c>), not on first use: one bad value
/// per section refuses startup with a message naming the key.
/// </summary>
public sealed class StartupValidationTests
{
    [Fact]
    public async Task The_development_and_production_baselines_start()
    {
        await using var development = new AyrportApiFactory();
        development.CreateClient();
        await using var production = new AyrportApiFactory(AyrportApiFactory.Production(), "Production");
        production.CreateClient();
    }

    public static TheoryData<string, string, string?, string> Refused => new()
    {
        { "Development", "ArtifactProtocol:Version", "2", "ArtifactProtocol:Version" },
        { "Development", "Links:documentation", "docs.example.test", "Links:documentation" },
        { "Development", "App:PublicUrl", "/relative", "App:PublicUrl" },
        { "Development", "Accounts:ClientSecret", "", "Accounts:ClientSecret" },
        { "Production", "Accounts:Issuer", "http://idp.example.test/realms/ayrport", "Accounts:Issuer" },
        { "Development", "Instance:Id", "Star Port", "Instance:Id" },
        { "Production", "Database:MaxPoolSize", "0", "Database:MaxPoolSize" },
        { "Development", "ForwardedHeaders:KnownNetworks:0", "proxy.internal", "ForwardedHeaders:KnownNetworks" },
        { "Development", "ForwardedHeaders:ForwardLimit", "0", "ForwardedHeaders:ForwardLimit" },
        { "Development", "GameDelivery:AppOrigin", "http://app.ayrport.localhost:4200/studio", "GameDelivery:AppOrigin" },
        { "Production", "GameDelivery:Enabled", "true", "GameDelivery:RootDomain" },
        { "Development", "Storage:Root", "", "Storage:Root" },
        { "Production", "Storage:Mode", "gcs", "Storage:UploadBucket" },
        { "Development", "Processing:WorkerEnabled", "true", "Processing:WorkerEnabled requires" },
        { "Development", "Catalog:Labels:0:Vaules:0:Key", "poem", "Vaules" },
        { "Development", "Catalog:Labels:1:Key", "genre", "Catalog:Labels" },
        { "Development", "Ai:Provider", "gemini", "Ai:ApiKey" },
        { "Development", "Ai:MaxModelCallsPerWorkspacePerDay", "-1", "Ai:MaxModelCallsPerWorkspacePerDay" },
        { "Development", "Operator:Subjects:0", " operator", "Operator:Subjects:0" },
        { "Production", "Retention:InactiveReleasesDays", "0", "Retention:InactiveReleasesDays" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_bad_value_refuses_startup(string environment, string key, string? value, string message)
    {
        var settings = environment == "Production"
            ? AyrportApiFactory.Production(new() { [key] = value })
            : new Dictionary<string, string?> { [key] = value };
        await using var factory = new AyrportApiFactory(settings, environment);

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(message, error.ToString());
    }

    /// <summary>
    /// The entry point runs on a thread of its own and carries on once it has built the host. A refused setting must
    /// reach the caller as itself even when that thread gets there first, as it may on a loaded machine.
    /// </summary>
    [Theory]
    [InlineData("App:PublicUrl", "/relative")]
    [InlineData("Instance:Id", "Star Port")]
    public async Task A_refused_setting_is_reported_even_when_the_entry_point_runs_ahead(string key, string value)
    {
        await using var factory = new AyrportApiFactory(new() { [key] = value })
        {
            StartDelay = TimeSpan.FromMilliseconds(500)
        };

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.False(error is ObjectDisposedException, error.ToString());
        Assert.Contains(key, error.ToString());
    }

    [Theory]
    [InlineData("Storage:Mode", "s3")]
    [InlineData("Processing:Mode", "none")]
    [InlineData("Database:Migrate", "always")]
    [InlineData("Processing:WorkerEnabled", "sometimes")]
    [InlineData("GameDelivery:Port", "eighty")]
    [InlineData("Retention:LapsedPublishingDays", "ninety")]
    public async Task A_value_of_the_wrong_type_or_a_removed_name_refuses_startup(string key, string value)
    {
        await using var factory = new AyrportApiFactory(new() { [key] = value });

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(key, error.ToString());
    }

    [PostgresFact]
    public async Task Migrate_startup_validates_every_setting_before_touching_the_database()
    {
        var server = PostgresFactAttribute.ServerConnectionString;
        await using var database = await TemporaryDatabase.CreateAsync(server);
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = database.ConnectionString,
            ["Database:Migrate"] = "startup",
            ["Links:documentation"] = "docs.example.test"
        };

        await using (var refused = new AyrportApiFactory(settings))
            Assert.Contains("Links:documentation", Assert.ThrowsAny<Exception>(() => refused.CreateClient()).ToString());
        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'", connection);
            Assert.Equal(0L, await command.ExecuteScalarAsync());
        }

        settings["Links:documentation"] = "https://docs.example.test";
        await using (var started = new AyrportApiFactory(settings))
            started.CreateClient();
        await using var db = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public void A_startup_failure_is_described_on_one_line()
    {
        var failure = new AggregateException(
            new Microsoft.Extensions.Options.OptionsValidationException("Accounts", typeof(object), ["Accounts:Issuer is required."]),
            new InvalidOperationException("Outer.", new InvalidOperationException("Inner\nreason.")));

        Assert.Equal("Accounts:Issuer is required: Outer: Inner reason.",
            Ayrport.Api.Startup.StartupFailure.Describe(failure));
        Assert.Equal("Database:Host is required; Database:MaxPoolSize must be between 1 and 100.",
            Ayrport.Api.Startup.StartupFailure.Describe(new Microsoft.Extensions.Options.OptionsValidationException(
                "Database", typeof(object), ["Database:Host is required.", "Database:MaxPoolSize must be between 1 and 100."])));
    }
}
