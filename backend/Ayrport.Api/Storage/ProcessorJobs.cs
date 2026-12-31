using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Storage;

/// <summary>Minimal in-cluster client with a service account limited to processor Jobs.</summary>
public sealed class ProcessorJobs : IDisposable
{
    /// <summary>
    /// Seconds Kubernetes keeps a finished Job before deleting it. The worker deletes each Job as soon as its result
    /// is recorded; this is the backstop for a delete that failed or a worker that stopped, so a finished Job holds
    /// the processor namespace's Job quota for minutes at most. A Job that goes before the worker collected it is
    /// created again.
    /// </summary>
    public const int FinishedJobTtlSeconds = 300;

    private const string ServiceAccount = "/var/run/secrets/kubernetes.io/serviceaccount";
    private static readonly JsonSerializerOptions JobJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };
    private readonly HttpClient client;
    private readonly Func<CancellationToken, Task<string>> token;
    private readonly string namespaceName;
    private readonly string image;
    private readonly string jobServiceAccount;
    private readonly string? runtimeClassName;
    private readonly string instanceName;
    private readonly IReadOnlyList<string> storageAddresses;
    private readonly ILogger logger;
    private bool full;

    /// <summary>The in-cluster client: the API server, CA and token of the pod's service account.</summary>
    public ProcessorJobs(IOptions<ProcessingOptions> options, ILogger<ProcessorJobs> logger)
        : this(options.Value, InCluster(), logger)
    {
    }

    private ProcessorJobs(ProcessingOptions options, (Uri ApiServer, HttpMessageHandler Handler) cluster, ILogger logger)
        : this(options, cluster.Handler, cluster.ApiServer, ServiceAccountTokenAsync, logger)
    {
    }

    /// <summary>A client for <paramref name="apiServer"/> through <paramref name="handler"/> (tests, or a cluster
    /// reached from outside).</summary>
    public ProcessorJobs(ProcessingOptions options, HttpMessageHandler handler, Uri apiServer,
        Func<CancellationToken, Task<string>> token, ILogger logger)
    {
        // ProcessingOptionsValidator requires these for the processing worker, the only user of this client.
        namespaceName = options.Namespace is { Length: > 0 } ns ? ns :
            throw new InvalidOperationException("Processing:Namespace is required.");
        image = options.Image is { Length: > 0 } configuredImage ? configuredImage :
            throw new InvalidOperationException("Processing:Image is required.");
        jobServiceAccount = options.JobServiceAccount;
        runtimeClassName = string.IsNullOrEmpty(options.RuntimeClassName) ? null : options.RuntimeClassName;
        instanceName = options.InstanceName is { Length: > 0 } instance ? instance :
            throw new InvalidOperationException("Processing:InstanceName is required.");
        storageAddresses = options.StorageAddresses;
        this.token = token;
        this.logger = logger;
        client = new HttpClient(handler) { BaseAddress = apiServer, Timeout = TimeSpan.FromSeconds(15) };
    }

    /// <summary>The API server first, so outside a cluster the error says so before any file is read.</summary>
    private static (Uri, HttpMessageHandler) InCluster()
    {
        var apiServer = InClusterApiServer();
        return (apiServer, ClusterCaHandler(Path.Combine(ServiceAccount, "ca.crt")));
    }

    private static Uri InClusterApiServer()
    {
        var host = Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_HOST") ??
            throw new InvalidOperationException("The Kubernetes API host is missing.");
        var port = Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_PORT") ?? "443";
        return new UriBuilder("https", host, int.Parse(port)).Uri;
    }

    /// <summary>
    /// A handler that trusts only the cluster's CA bundle (the service account's <c>ca.crt</c>: one or more PEM
    /// certificates, no private key) and checks the API server's name.
    /// </summary>
    public static SocketsHttpHandler ClusterCaHandler(string caBundlePath)
    {
        // Check the mount at startup, then re-read it on each TLS handshake. Projected
        // volumes can replace the symlink atomically, including during CA rotation.
        WithRoots(_ => true);
        return new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions =
            {
                RemoteCertificateValidationCallback = (_, certificate, serverChain, errors) =>
                {
                    if (certificate is not X509Certificate2 server ||
                        (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0) return false;
                    return WithRoots(roots =>
                    {
                        using var chain = new X509Chain();
                        var policy = chain.ChainPolicy;
                        policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                        policy.CustomTrustStore.AddRange(roots);
                        policy.RevocationMode = X509RevocationMode.NoCheck;
                        policy.DisableCertificateDownloads = true;
                        policy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1"));
                        if (serverChain != null)
                            foreach (var entry in serverChain.ChainElements.Cast<X509ChainElement>().Skip(1))
                                policy.ExtraStore.Add(entry.Certificate);
                        return chain.Build(server);
                    });
                }
            }
        };

        bool WithRoots(Func<X509Certificate2Collection, bool> check)
        {
            var roots = new X509Certificate2Collection();
            try
            {
                roots.ImportFromPemFile(caBundlePath);
                if (roots.Count == 0)
                    throw new InvalidOperationException($"{caBundlePath} holds no certificate.");
                return check(roots);
            }
            finally
            {
                foreach (var root in roots) root.Dispose();
            }
        }
    }

    private static async Task<string> ServiceAccountTokenAsync(CancellationToken ct) =>
        (await File.ReadAllTextAsync(Path.Combine(ServiceAccount, "token"), ct)).Trim();

    private string PathFor(string? jobName = null) =>
        $"apis/batch/v1/namespaces/{Uri.EscapeDataString(namespaceName)}/jobs" +
        (jobName is null ? "" : "/" + Uri.EscapeDataString(jobName));

    public static string Name(Guid uploadId) => "ayrport-" + uploadId.ToString("N");

    /// <summary>A game media Job's name, 47 characters.</summary>
    public static string MediaName(Guid mediaId) => "ayrport-media-" + mediaId.ToString("N");

    public Task<ProcessorJobState> GetAsync(Guid uploadId, CancellationToken ct) => GetAsync(Name(uploadId), ct);

    public async Task<ProcessorJobState> GetAsync(string jobName, CancellationToken ct)
    {
        using var request = await RequestAsync(HttpMethod.Get, PathFor(jobName), ct);
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return ProcessorJobState.Missing;
        response.EnsureSuccessStatusCode();
        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct),
            cancellationToken: ct);
        if (!body.RootElement.TryGetProperty("status", out var status)) return ProcessorJobState.Running;
        if (status.TryGetProperty("succeeded", out var succeeded) && succeeded.GetInt32() > 0)
            return ProcessorJobState.Succeeded;
        if (status.TryGetProperty("failed", out var failed) && failed.GetInt32() > 0)
            return ProcessorJobState.Failed;
        return ProcessorJobState.Running;
    }

    public Task<bool> CreateAsync(Guid uploadId, string sourceUrl, string outputUrl, CancellationToken ct) =>
        CreateAsync(Name(uploadId), ["--remote", sourceUrl, outputUrl], ct);

    /// <summary>
    /// Creates one restricted processor Job running the processor with <paramref name="arguments"/>. False when the
    /// namespace's quota has no place for it yet: the upload waits, and the worker asks again on its next pass.
    /// </summary>
    public async Task<bool> CreateAsync(string name, string[] arguments, CancellationToken ct)
    {
        var job = new
        {
            apiVersion = "batch/v1", kind = "Job",
            metadata = new { name, @namespace = namespaceName,
                labels = new Dictionary<string, string>
                {
                    ["app.kubernetes.io/name"] = "ayrport",
                    ["app.kubernetes.io/instance"] = instanceName,
                    ["app.kubernetes.io/component"] = "processor"
                } },
            spec = new
            {
                backoffLimit = 0, activeDeadlineSeconds = 600, ttlSecondsAfterFinished = FinishedJobTtlSeconds,
                template = new
                {
                    metadata = new { labels = new Dictionary<string, string>
                        {
                            ["app.kubernetes.io/name"] = "ayrport",
                            ["app.kubernetes.io/instance"] = instanceName,
                            ["app.kubernetes.io/component"] = "processor"
                        } },
                    spec = new
                    {
                        restartPolicy = "Never", automountServiceAccountToken = false,
                        enableServiceLinks = false,
                        serviceAccountName = jobServiceAccount, runtimeClassName,
                        // The host of the signed URLs, the only one the processor opens (RemotePackageProcessor).
                        hostAliases = storageAddresses.Count == 0 ? null : storageAddresses
                            .Select(ip => new { ip, hostnames = new[] { "storage.googleapis.com" } }).ToArray(),
                        securityContext = new { runAsNonRoot = true, runAsUser = 10001L,
                            runAsGroup = 10001L, seccompProfile = new { type = "RuntimeDefault" } },
                        containers = new[]
                        {
                            new
                            {
                                name = "processor", image,
                                command = new[] { "dotnet", "/app/Ayrport.Processor.dll" },
                                args = arguments,
                                env = new[]
                                {
                                    new { name = "ArtifactProtocol__Version", value = Application.Publishing.GamePackageManifest
                                        .ArtifactSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) }
                                },
                                securityContext = new { allowPrivilegeEscalation = false,
                                    readOnlyRootFilesystem = true, capabilities = new { drop = new[] { "ALL" } } },
                                resources = new { requests = new Dictionary<string, string>
                                    { ["cpu"] = "250m", ["memory"] = "512Mi", ["ephemeral-storage"] = "1Gi" },
                                    limits = new Dictionary<string, string>
                                    { ["cpu"] = "2", ["memory"] = "2Gi", ["ephemeral-storage"] = "3Gi" } },
                                volumeMounts = new[] { new { name = "scratch", mountPath = "/tmp" } }
                            }
                        },
                        volumes = new[] { new { name = "scratch", emptyDir = new { sizeLimit = "2Gi" } } }
                    }
                }
            }
        };
        using var request = await RequestAsync(HttpMethod.Post, PathFor(), ct);
        request.Content = JsonContent.Create(job, options: JobJson);
        using var response = await client.SendAsync(request, ct);
        // Kubernetes answers 403 for a full quota and for a missing permission. Only the message tells them apart.
        if (response.StatusCode == HttpStatusCode.Forbidden &&
            (await response.Content.ReadAsStringAsync(ct)).Contains("exceeded quota", StringComparison.Ordinal))
        {
            if (!full) logger.LogInformation("Every place for a processor Job is taken; uploads wait for the next one");
            full = true;
            return false;
        }
        if (response.StatusCode != HttpStatusCode.Conflict) response.EnsureSuccessStatusCode();
        full = false;
        return true;
    }

    /// <summary>
    /// Deletes a finished Job and its pod at once, so it stops counting toward the processor namespace's Job quota.
    /// A missing Job is already gone.
    /// </summary>
    public async Task DeleteAsync(string jobName, CancellationToken ct)
    {
        using var request = await RequestAsync(HttpMethod.Delete,
            PathFor(jobName) + "?propagationPolicy=Background", ct);
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode != HttpStatusCode.NotFound) response.EnsureSuccessStatusCode();
    }

    private async Task<HttpRequestMessage> RequestAsync(HttpMethod method, string path, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",
            await token(ct));
        return request;
    }

    public void Dispose() => client.Dispose();
}

public enum ProcessorJobState { Missing, Running, Succeeded, Failed }
