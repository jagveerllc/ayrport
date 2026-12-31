using Microsoft.Extensions.Options;

namespace Ayrport.Api.Storage;

/// <summary>Where uploads and release files are kept (<c>Storage:Mode</c>).</summary>
public enum StorageMode
{
    /// <summary>No storage: uploads and work delivery answer 503.</summary>
    Disabled,

    /// <summary>The filesystem under <see cref="StorageOptions.Root"/>. Uploads to it run in Development only.</summary>
    Local,

    /// <summary>Private Google Cloud Storage buckets. The API streams files to players. Processor Jobs use signed URLs.</summary>
    Gcs
}

/// <summary>The <c>Storage</c> configuration section.</summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    public StorageMode Mode { get; set; } = StorageMode.Disabled;

    /// <summary>Local storage's directory, relative to the content root unless absolute.</summary>
    public string? Root { get; set; }

    public string? UploadBucket { get; set; }

    public string? ReleaseBucket { get; set; }
}

/// <summary>
/// Fails startup when GCS storage lacks a bucket, or when local storage in Development (where uploads and the
/// local processor write to it) lacks <c>Storage:Root</c>.
/// </summary>
public sealed class StorageOptionsValidator(IHostEnvironment environment) : IValidateOptions<StorageOptions>
{
    public ValidateOptionsResult Validate(string? name, StorageOptions options)
    {
        var failures = new List<string>();
        switch (options.Mode)
        {
            case StorageMode.Disabled:
                break;
            case StorageMode.Local:
                if (environment.IsDevelopment() && string.IsNullOrWhiteSpace(options.Root))
                    failures.Add("Storage:Root is required when Storage:Mode is 'local'.");
                break;
            case StorageMode.Gcs:
                if (string.IsNullOrWhiteSpace(options.UploadBucket))
                    failures.Add("Storage:UploadBucket is required when Storage:Mode is 'gcs'.");
                if (string.IsNullOrWhiteSpace(options.ReleaseBucket))
                    failures.Add("Storage:ReleaseBucket is required when Storage:Mode is 'gcs'.");
                break;
            default:
                failures.Add("Storage:Mode must be 'disabled', 'local' or 'gcs'.");
                break;
        }
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>How uploaded packages are validated (<c>Processing:Mode</c>).</summary>
public enum ProcessingMode
{
    /// <summary>No processing: uploads answer 503 and the web app offers no kind to publish.</summary>
    Disabled,

    /// <summary>A credential-cleared child process on this machine. Development only, with local storage.</summary>
    Local,

    /// <summary>One restricted Kubernetes Job per upload, dispatched by the processing worker, with GCS storage.</summary>
    Job
}

/// <summary>The <c>Processing</c> configuration section.</summary>
public sealed class ProcessingOptions
{
    public const string SectionName = "Processing";

    public ProcessingMode Mode { get; set; } = ProcessingMode.Disabled;

    /// <summary>The processor image for Jobs, pinned by digest.</summary>
    public string? Image { get; set; }

    /// <summary>The namespace processor Jobs run in.</summary>
    public string? Namespace { get; set; }

    /// <summary>The release name, set as the Jobs' <c>app.kubernetes.io/instance</c> label.</summary>
    public string? InstanceName { get; set; }

    public string JobServiceAccount { get; set; } = "ayrport-processor";

    /// <summary>The local processor's assembly. Defaults to the packaged or the locally built one.</summary>
    public string? ProcessorPath { get; set; }

    /// <summary>
    /// True only on the trusted processing worker, which dispatches Jobs. The public API never runs it.
    /// </summary>
    public bool WorkerEnabled { get; set; }

    /// <summary>For service registration, before options are built.</summary>
    public static bool IsWorker(IConfiguration configuration) =>
        configuration.GetSection(SectionName).Get<ProcessingOptions>()?.WorkerEnabled == true;

    public string? RuntimeClassName { get; set; }

    /// <summary>
    /// The IP addresses at which a Job finds the storage of its signed URLs. With these it looks up no name, so its
    /// network may be closed to everything else. Empty: it asks DNS.
    /// </summary>
    public List<string> StorageAddresses { get; set; } = [];

    /// <summary>
    /// How many files one person or key may upload in a minute. Each takes a processor for some seconds.
    /// </summary>
    public int UploadsPerMinute { get; set; } = 5;

    public bool PublishingAvailable => Mode is ProcessingMode.Local or ProcessingMode.Job;
}

/// <summary>
/// Fails startup when the processing worker is enabled without GCS storage, Job mode and the Job settings.
/// </summary>
public sealed class ProcessingOptionsValidator(IOptions<StorageOptions> storage) : IValidateOptions<ProcessingOptions>
{
    public ValidateOptionsResult Validate(string? name, ProcessingOptions options)
    {
        var failures = new List<string>();
        if (!Enum.IsDefined(options.Mode))
            failures.Add("Processing:Mode must be 'disabled', 'local' or 'job'.");
        if (string.IsNullOrWhiteSpace(options.JobServiceAccount))
            failures.Add("Processing:JobServiceAccount must not be empty.");
        if (options.RuntimeClassName is { Length: > 0 } runtime &&
            (runtime.Length > 253 || runtime.Split('.').Any(part => part.Length > 63 ||
                !System.Text.RegularExpressions.Regex.IsMatch(part, @"\A[a-z0-9](?:[-a-z0-9]*[a-z0-9])?\z"))))
            failures.Add("Processing:RuntimeClassName must be a Kubernetes runtime class name.");
        if (options.StorageAddresses.Any(address => !System.Net.IPAddress.TryParse(address, out _)))
            failures.Add("Processing:StorageAddresses must be IP addresses.");
        if (options.UploadsPerMinute is < 1 or > 600)
            failures.Add("Processing:UploadsPerMinute must be 1 to 600.");
        if (options.WorkerEnabled)
        {
            if (storage.Value.Mode != StorageMode.Gcs || options.Mode != ProcessingMode.Job)
                failures.Add("Processing:WorkerEnabled requires Storage:Mode 'gcs' and Processing:Mode 'job'.");
            if (string.IsNullOrWhiteSpace(options.Namespace))
                failures.Add("Processing:Namespace is required for the processing worker.");
            if (string.IsNullOrWhiteSpace(options.Image))
                failures.Add("Processing:Image is required for the processing worker.");
            if (string.IsNullOrWhiteSpace(options.InstanceName))
                failures.Add("Processing:InstanceName is required for the processing worker.");
        }
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
