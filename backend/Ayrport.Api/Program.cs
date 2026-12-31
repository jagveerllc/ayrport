using System.Text.Json.Serialization;
using Ayrport.Api.Auth;
using Ayrport.Api.Delivery;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Mcp;
using Ayrport.Api.MediaJobs;
using Ayrport.Api.Remixes;
using Ayrport.Api.Middleware;
using Ayrport.Api.Startup;
using Ayrport.Api.Suggestions;
using Ayrport.Api.Storage;
using Ayrport.Api.Workspaces;
using Ayrport.Application.Activity;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Infrastructure.Accounts;
using Ayrport.Infrastructure.Database;
using Ayrport.Infrastructure.Reports;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Database;
using Jagveer.Platform.Runtime.Email;
using Jagveer.Platform.Runtime.Handlers;
using Jagveer.Platform.Runtime.Hosting;
using Jagveer.Platform.Runtime.Keys;
using Jagveer.Platform.Runtime.Measurement;
using Jagveer.Platform.Runtime.Problems;
using Jagveer.Platform.Runtime.Profiles;
using Jagveer.Platform.Runtime.RateLimits;
using Jagveer.Platform.Runtime.Reports;
using Jagveer.Platform.Runtime.Settings;
using Jagveer.Platform.Runtime.SignIn;

// A refused startup (an invalid setting, an unreachable database) exits 1 with one line saying why, rather than as an
// unhandled exception, which aborts the process (and, as PID 1 in a container, exits 139).
if (args is ["--healthcheck" or "--wait-for-api", ..])
{
    return await ContainerProbe.RunAsync(args);
}

try
{
    var builder = WebApplication.CreateBuilder(args);
    var config = builder.Configuration;
    var services = builder.Services;
    builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestHeadersTotalSize = 64 * 1024);

    // Optional free-form settings, loaded last so they override everything else. The Helm chart mounts
    // config.extraAppSettings here; it is how deployments supply nested values that are awkward as environment variables.
    config.AddJsonFile(Path.Combine(builder.Environment.ContentRootPath, "config", "appsettings.extra.json"),
        optional: true, reloadOnChange: false);
    if (!GamePackageManifest.Compatible(config["ArtifactProtocol:Version"]))
        throw new InvalidOperationException("ArtifactProtocol:Version must match the installed release schema.");

    services.AddDatabase<AyrportDbContext>(config);
    if (await builder.MigrateOnlyAsync(ReleaseSchemaCheck.RequireAsync)) return 0;

    var instance = InstanceConfigurationReader.ReadProduct(config, "ayrport", "apiKeys", "mcp", "connectors", "publishing",
        "discovery", "processing", "delivery", "publicAccess", "authoring");
    // The tools that make a title in Studio go together: without them, none of their own settings counts.
    if (!instance.Enabled("authoring"))
        config.AddInMemoryCollection(new[] { "Projects", "StudioMedia", "Remixes", "Suggestions" }
            .Select(tool => KeyValuePair.Create<string, string?>(tool + ":Enabled", "false")));
    var worker = ProcessingOptions.IsWorker(config);
    if (!worker) SuggestionEndpoints.Register(services, config);
    if (!worker)
    {
        MediaJobEndpoints.Register(services, config);
        RemixEndpoints.Register(services, config);
        services.AddScoped<IRemixAdmission, RemixAdmission>();
    }
    services.AddSingleton(instance);
    services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
    services
        .AddHosting<AyrportDbContext>(config)
        .AddProblems()
        .AddAyrportApplication(config)
        .AddAccounts<AyrportDbContext>(config, "ayrport")
        .AddProfiles<PublicPeople>()
        .AddPurchases(config, title => Guid.TryParseExact(title, "D", out _))
        .AddRateLimits(config)
        .AddSingleton(_ => new SubjectRateLimits())
        .AddCors()
        .AddOutputCache();
    services
        .AddSignIn()
        .AddApiKeys<ApiKeyRules>("ayrport_pat_", AgentScopes.All)
        .AddConnections<AssistantAdmission>(instance.Instance.Name ?? "Ayrport", instance.Enabled("connectors"), AgentScopes.All);
    services.AddAyrportWorkspaces(config, instance);
    services.AddAyrportGameDelivery(config);
    services.AddAyrportStorage(config, builder.Environment, instance);
    services.AddAyrportMcp(config, instance);
    if (!worker)
        services.AddReports<ReportableContent>().AddScoped<IAccountEraser, AccountEraser>().AddScoped<ITeamEraser, WorkspaceEraser>()
            .AddAccountsWorker<AyrportDbContext>().AddNotificationEmails<UnseenNotifications>()
            .AddHostedService<CreatorWithdrawalWorker>();

    var app = builder.Build();
    await app.MigrateAtStartAsync(ReleaseSchemaCheck.RequireAsync);

    app.UseHosting();
    app.UseRouting();
    // Game content hosts never reach the API, health endpoints or a service worker.
    app.UseGameHostIsolation();
    app.UseProblems();
    // A state-changing API request from another site, or from a game's origin, is refused.
    app.UseCrossSiteRequestGuard();
    app.MapHealth();
    // A processing pod answers health probes only, even on the cluster network.
    if (!worker)
    {
        app.UseWebSockets();
        app.UseCors();
        app.UseAdministration(instance.Instance.Id);
        app.UseAccounts();
        app.UseAgentGrants();
        // Features:publicAccess=false: only people Accounts admits to this instance browse it.
        if (!instance.Enabled("publicAccess")) app.UseMiddleware<PrivateInstanceMiddleware>();

        app.UseOutputCache();
        app.MapConfig("Ayrport", WebSettings.Shown(instance, app.Services.GetRequiredService<CatalogOptions>()), WebSettings.Read);
        app.MapConnections();
        app.MapApiKeys();
        app.MapReports();
        app.MapProfiles();
        app.MapSettings();
        app.MapBrowserActions("game_started", "title_shared");
        app.MapAyrportMcp();
        app.MapAyrportEndpoints();
        MediaJobEndpoints.Map(app);
        RemixEndpoints.Map(app);
        RemixAdmission.Map(app);
    }

    await app.RunAsync();
    return 0;
}
catch (Exception error) when (System.Reflection.Assembly.GetEntryAssembly() == typeof(Program).Assembly)
{
    // Only when this is the process: in tests, WebApplicationFactory runs this entry point and expects its failures.
    Console.Error.WriteLine($"Startup failed: {StartupFailure.Describe(error)}");
    return 1;
}

public partial class Program;
