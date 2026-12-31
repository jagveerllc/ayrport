using Ayrport.Api.Delivery;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Application.Access;
using Ayrport.Application.Retention;
using Ayrport.Tests.TestSupport;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Configuration;

/// <summary>Ayrport's own settings, on valid and invalid values. The shared packages test the rest.</summary>
public sealed class OptionsValidatorTests
{
    private static readonly TestHostEnvironment Development = TestHostEnvironment.Development;
    private static readonly TestHostEnvironment Production = TestHostEnvironment.Production;

    // ---- Retention ----

    [Fact]
    public void Retention_keeps_everything_by_default_and_accepts_periods_of_1_to_3650_days()
    {
        Assert.True(new RetentionOptionsValidator().Validate(null, new RetentionOptions()).Succeeded);
        Assert.True(new RetentionOptionsValidator().Validate(null, new RetentionOptions
        {
            LapsedPublishingDays = 1, HiddenWorksDays = 3650, InactiveReleasesDays = 30,
            OrphanedUploadsDays = 7
        }).Succeeded);
    }

    [Theory]
    [InlineData(RetentionCategory.LapsedPublishing, 0)]
    [InlineData(RetentionCategory.HiddenWorks, -1)]
    [InlineData(RetentionCategory.InactiveReleases, 3651)]
    [InlineData(RetentionCategory.OrphanedUploads, 100000)]
    public void Retention_refuses_a_period_outside_1_to_3650_days(RetentionCategory category, int days)
    {
        var options = new RetentionOptions();
        typeof(RetentionOptions).GetProperty(category + "Days")!.SetValue(options, days);

        var result = new RetentionOptionsValidator().Validate(null, options);

        Assert.False(result.Succeeded);
        Assert.Contains($"Retention:{category}Days", Assert.Single(result.Failures!));
    }

    // ---- WorkDelivery ----

    [Fact]
    public void WorkDelivery_needs_nothing_when_disabled_and_accepts_https_origins()
    {
        Assert.True(new WorkDeliveryOptionsValidator(Production).Validate(null, new WorkDeliveryOptions()).Succeeded);
        Assert.True(new WorkDeliveryOptionsValidator(Production).Validate(null, Delivery()).Succeeded);

        var local = Delivery("games.ayrport.localhost", "http", "http://app.ayrport.localhost:4200");
        local.Port = 5084;
        Assert.True(new WorkDeliveryOptionsValidator(Development).Validate(null, local).Succeeded);
        Assert.Equal("http://g-l" + Guid.Empty.ToString("N") + ".games.ayrport.localhost:5084",
            new WorkDeliverySettings(Options.Create(local)).Origin(Guid.Empty));
    }

    [Theory]
    [InlineData("Production", "", "https", "https://app.example.com", "WorkDelivery:RootDomain")]
    [InlineData("Production", "games.example.com/x", "https", "https://app.example.com", "WorkDelivery:RootDomain")]
    [InlineData("Production", "127.0.0.1", "https", "https://app.example.com", "WorkDelivery:RootDomain")]
    [InlineData("Production", "games.example.com", "http", "https://app.example.com", "WorkDelivery:Scheme")]
    [InlineData("Production", "games.example.com", "https", "http://app.example.com", "WorkDelivery:AppOrigin")]
    [InlineData("Production", "games.example.com", "https", "https://app.example.com/studio", "WorkDelivery:AppOrigin")]
    [InlineData("Production", "games.example.com", "https", "", "WorkDelivery:AppOrigin")]
    [InlineData("Development", "example.com", "https", "https://app.example.com", "WorkDelivery:AppOrigin must not be")]
    [InlineData("Production", "app.example.com", "https", "https://app.example.com", "WorkDelivery:AppOrigin must not be")]
    public void WorkDelivery_refuses_an_unsafe_origin_setup(
        string environment, string root, string scheme, string appOrigin, string message)
    {
        var result = new WorkDeliveryOptionsValidator(new TestHostEnvironment(environment))
            .Validate(null, Delivery(root, scheme, appOrigin));

        Assert.True(result.Failed);
        Assert.Contains(message, result.FailureMessage);
    }

    [Fact]
    public void WorkDelivery_refuses_a_port_out_of_range()
    {
        var options = Delivery();
        options.Port = 70000;
        Assert.Contains("WorkDelivery:Port", new WorkDeliveryOptionsValidator(Production).Validate(null, options).FailureMessage);
    }

    [Fact]
    public void Shared_libraries_are_opt_in_and_each_version_has_a_distinct_name_and_digest()
    {
        var validator = new WorkDeliveryOptionsValidator(Production);
        var options = Delivery();
        Assert.Empty(options.SharedLibraries);
        options.SharedLibraries =
        [
            new() { Name = "Engine 1", Kind = "wasm", Sha256 = new string('a', 64) },
            new() { Name = "Engine 2", Kind = "wasm", Sha256 = new string('b', 64) },
            new() { Name = "Scene library", Kind = "javascript", Sha256 = new string('c', 64) }
        ];
        Assert.True(validator.Validate(null, options).Succeeded);
        options.SharedLibraries[2].Name = "engine 1";
        options.SharedLibraries[2].Sha256 = options.SharedLibraries[1].Sha256;
        var invalid = validator.Validate(null, options);
        Assert.Contains("WorkDelivery:SharedLibraries:2:Name", invalid.FailureMessage);
        Assert.Contains("WorkDelivery:SharedLibraries:2:Sha256", invalid.FailureMessage);
    }

    [Theory]
    [InlineData("", "wasm", 'b', 64, "Name")]
    [InlineData("Engine", "html", 'c', 64, "Kind")]
    [InlineData("Engine", "javascript", 'f', 63, "Sha256")]
    [InlineData("Engine", "wasm", 'A', 64, "Sha256")]
    [InlineData("Engine", "wasm", 'z', 64, "Sha256")]
    public void Shared_libraries_refuse_invalid_pins(string name, string kind, char digit, int length, string field)
    {
        var options = Delivery();
        options.SharedLibraries = [new() { Name = name, Kind = kind, Sha256 = new string(digit, length) }];
        var result = new WorkDeliveryOptionsValidator(Production).Validate(null, options);
        Assert.Contains($"WorkDelivery:SharedLibraries:0:{field}", result.FailureMessage);
    }

    // ---- Storage and Processing ----

    [Theory]
    [InlineData(StorageMode.Disabled, null, null, null, "Production")]
    [InlineData(StorageMode.Local, "../../data", null, null, "Development")]
    [InlineData(StorageMode.Local, null, null, null, "Production")]
    [InlineData(StorageMode.Gcs, null, "uploads", "releases", "Production")]
    public void Storage_accepts_each_mode_with_its_settings(
        StorageMode mode, string? root, string? uploads, string? releases, string environment)
    {
        var options = new StorageOptions { Mode = mode, Root = root, UploadBucket = uploads, ReleaseBucket = releases };
        Assert.True(new StorageOptionsValidator(new TestHostEnvironment(environment)).Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData(StorageMode.Local, null, null, null, "Storage:Root")]
    [InlineData(StorageMode.Gcs, null, null, "releases", "Storage:UploadBucket")]
    [InlineData(StorageMode.Gcs, null, "uploads", " ", "Storage:ReleaseBucket")]
    [InlineData((StorageMode)4, null, null, null, "Storage:Mode")]
    public void Storage_refuses_a_mode_without_its_settings(
        StorageMode mode, string? root, string? uploads, string? releases, string key)
    {
        var options = new StorageOptions { Mode = mode, Root = root, UploadBucket = uploads, ReleaseBucket = releases };
        Assert.Contains(key, new StorageOptionsValidator(Development).Validate(null, options).FailureMessage);
    }

    [Fact]
    public void Processing_accepts_the_api_and_the_processing_worker()
    {
        var gcs = Options.Create(new StorageOptions { Mode = StorageMode.Gcs });
        Assert.True(new ProcessingOptionsValidator(gcs).Validate(null, new ProcessingOptions { Mode = ProcessingMode.Job }).Succeeded);
        Assert.True(new ProcessingOptionsValidator(gcs).Validate(null, Worker()).Succeeded);
        Assert.False(new ProcessingOptions().PublishingAvailable);
        Assert.True(new ProcessingOptions { Mode = ProcessingMode.Local }.PublishingAvailable);
    }

    [Theory]
    [InlineData(StorageMode.Local, ProcessingMode.Job, "Processing:WorkerEnabled requires")]
    [InlineData(StorageMode.Gcs, ProcessingMode.Local, "Processing:WorkerEnabled requires")]
    public void Processing_worker_needs_gcs_and_job_mode(StorageMode storage, ProcessingMode mode, string message)
    {
        var options = Worker();
        options.Mode = mode;
        var result = new ProcessingOptionsValidator(Options.Create(new StorageOptions { Mode = storage })).Validate(null, options);
        Assert.Contains(message, result.FailureMessage);
    }

    [Fact]
    public void Processing_worker_needs_its_job_settings()
    {
        var options = Worker();
        options.Namespace = "";
        options.Image = null;
        options.InstanceName = " ";
        options.JobServiceAccount = "";

        var result = new ProcessingOptionsValidator(Options.Create(new StorageOptions { Mode = StorageMode.Gcs }))
            .Validate(null, options);

        foreach (var key in new[] { "Processing:Namespace", "Processing:Image", "Processing:InstanceName", "Processing:JobServiceAccount" })
            Assert.Contains(key, result.FailureMessage);
    }

    [Theory]
    [InlineData("199.36.153.8", true)]
    [InlineData("storage.googleapis.com", false)]
    [InlineData("199.36.153.8/30", false)]
    public void Storage_addresses_are_ip_addresses(string address, bool accepted)
    {
        var options = Worker();
        options.StorageAddresses = [address];

        Assert.Equal(accepted, new ProcessingOptionsValidator(Options.Create(new StorageOptions { Mode = StorageMode.Gcs }))
            .Validate(null, options).Succeeded);
    }

    // ---- Operator and Sharing ----

    [Fact]
    public void Operator_accepts_exact_subjects()
    {
        var options = new OperatorOptions { Subjects = ["alice", "f3b1c2d4-0000-4000-8000-000000000000"] };
        Assert.True(new OperatorOptionsValidator().Validate(null, options).Succeeded);
        Assert.True(options.IsOperator("alice"));
        Assert.False(options.IsOperator("ALICE"));
        Assert.False(options.IsOperator(null));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" alice")]
    [InlineData("local\nuser")]
    public void Operator_refuses_subjects_that_could_never_match(string subject)
    {
        var result = new OperatorOptionsValidator().Validate(null, new OperatorOptions { Subjects = ["ok", subject] });
        Assert.Contains("Operator:Subjects:1", result.FailureMessage);
    }

    private static WorkDeliveryOptions Delivery(
        string root = "games.example.com", string scheme = "https", string appOrigin = "https://app.example.com") =>
        new() { Enabled = true, RootDomain = root, Scheme = scheme, AppOrigin = appOrigin };

    private static ProcessingOptions Worker() => new()
    {
        Mode = ProcessingMode.Job, WorkerEnabled = true, Namespace = "ayrport-processing",
        Image = "registry.example.com/ayrport-processor@sha256:0", InstanceName = "ayrport"
    };
}
