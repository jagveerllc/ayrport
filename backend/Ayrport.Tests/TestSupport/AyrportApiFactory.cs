using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Ayrport.Tests.TestSupport;

/// <summary>
/// Hosts the real API in memory. Settings are applied with <c>UseSetting</c>, so Program.cs sees them while it
/// registers services. By default it runs in Development against a database that is never opened, asks
/// <see cref="Accounts"/> about workspaces, and has none of the background workers that would poll them.
/// </summary>
public sealed class AyrportApiFactory(
    Dictionary<string, string?>? settings = null,
    string environment = "Development",
    Action<IWebHostBuilder>? configure = null) : WebApplicationFactory<Program>
{
    /// <summary>
    /// A pause between the entry point building the host and this factory starting it: the window a loaded machine
    /// stretches, in which the entry point's own thread runs on (<see cref="StartupValidationTests"/>).
    /// </summary>
    public TimeSpan StartDelay { get; init; }

    /// <summary>Who has which workspaces. Null keeps Ayrport's own client, for a test that answers its HTTP calls.</summary>
    public TestAccounts? Accounts { get; set; } = new();

    /// <summary>Where answers that visitors share are kept: nowhere, so that every test sees what is there now.</summary>
    public IOutputCacheStore Answers { get; init; } = new NothingKept();

    protected override IHost CreateHost(IHostBuilder builder)
    {
        if (StartDelay <= TimeSpan.Zero)
            return base.CreateHost(builder);
        var host = builder.Build();
        Thread.Sleep(StartDelay);
        host.Start();
        return host;
    }

    public const string UnusedDatabase = 
        "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;SSL Mode=Require";

    /// <summary>Settings a Production host needs besides the one a test is about.</summary>
    public static Dictionary<string, string?> Production(Dictionary<string, string?>? overrides = null)
    {
        var settings = new Dictionary<string, string?>(TestAccounts.Settings);
        foreach (var (key, value) in overrides ?? [])
            settings[key] = value;
        return settings;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("Database:Migrate", "skip");
        builder.UseSetting("ConnectionStrings:Database", UnusedDatabase);
        if (Accounts is not null)
            builder.UseTestAccounts(Accounts);
        foreach (var (key, value) in TestAccounts.Settings.Concat(ExampleLabels.Settings).Concat(settings ?? []))
            builder.UseSetting(key, value);
        builder.ConfigureTestServices(services =>
        {
            // Its timer would keep each stopped app in memory for two minutes.
            services.ConfigureHttpClientDefaults(http => http.SetHandlerLifetime(Timeout.InfiniteTimeSpan));
            services.AddSingleton(Answers);
            foreach (var worker in services.Where(IsWorker).ToList())
                services.Remove(worker);
            if (builder.GetSetting("ConnectionStrings:Database") == UnusedDatabase)
                services.AddSingleton<IDeletedAccounts, NobodyLeft>().RemoveAll<KnownWorkspaces>();
        });
        configure?.Invoke(builder);
    }

    private static bool IsWorker(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IHostedService) &&
        ((descriptor.ImplementationType ?? descriptor.ImplementationFactory?.Method.DeclaringType)?.Assembly is { } assembly) &&
        (assembly == typeof(Program).Assembly || assembly == typeof(IDeletedAccounts).Assembly);

    /// <summary>Every request of a signed-in person asks this first, and a host without a database has nobody to look up.</summary>
    private sealed class NobodyLeft : IDeletedAccounts
    {
        public Task<bool> ContainsAsync(string sub, CancellationToken ct) => Task.FromResult(false);
    }
}

/// <summary>Keeps no answer.</summary>
public sealed class NothingKept : IOutputCacheStore
{
    public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken) => ValueTask.FromResult<byte[]?>(null);

    public ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;
}

/// <summary>A host environment for constructing validators and services directly.</summary>
public sealed class TestHostEnvironment(string name = "Development") : IHostEnvironment
{
    public string EnvironmentName { get; set; } = name;
    public string ApplicationName { get; set; } = "Ayrport.Tests";
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();

    public static readonly TestHostEnvironment Development = new();
    public static readonly TestHostEnvironment Production = new("Production");
}
