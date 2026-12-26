using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Ayrport.Api.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ayrport.Tests.Publishing;

public sealed class ProcessorJobsTests
{
    /// <summary>
    /// The processing worker gets its Job client from DI, which must choose the in-cluster constructor (the other
    /// takes a handler and an API server, for tests). Outside a cluster that one says plainly what is missing.
    /// </summary>
    [Fact]
    public void Dependency_injection_builds_the_in_cluster_client()
    {
        using var provider = new ServiceCollection()
            .AddOptions<ProcessingOptions>()
            .Configure(o => (o.Namespace, o.Image, o.InstanceName) = ("ayrport-process", "processor", "t")).Services
            .AddLogging()
            .AddSingleton<ProcessorJobs>()
            .BuildServiceProvider();

        var error = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ProcessorJobs>());
        Assert.Equal("The Kubernetes API host is missing.", error.Message);
    }

    /// <summary>
    /// A service account's ca.crt holds certificates without a private key (sometimes several). The worker trusts
    /// exactly those: the API server's certificate must chain to one of them.
    /// </summary>
    [Fact]
    public void The_cluster_CA_bundle_is_read_without_a_key_and_is_the_only_trust()
    {
        using var clusterCa = Authority("CN=cluster-ca");
        using var otherCa = Authority("CN=other-ca");
        using var unrelatedCa = Authority("CN=unrelated-ca");
        var bundle = Path.Combine(Directory.CreateTempSubdirectory("ayrport-ca-").FullName, "ca.crt");
        File.WriteAllText(bundle, otherCa.ExportCertificatePem() + "\n" + clusterCa.ExportCertificatePem() + "\n");
        try
        {
            using var handler = ProcessorJobs.ClusterCaHandler(bundle);
            var check = handler.SslOptions.RemoteCertificateValidationCallback!;
            using var server = Issue(clusterCa, "CN=kubernetes");
            using var impostor = Issue(unrelatedCa, "CN=kubernetes");

            Assert.True(check(null!, server, null, SslPolicyErrors.RemoteCertificateChainErrors));
            Assert.False(check(null!, impostor, null, SslPolicyErrors.RemoteCertificateChainErrors));
            Assert.False(check(null!, server, null, SslPolicyErrors.RemoteCertificateNameMismatch));
            Assert.False(check(null!, null, null, SslPolicyErrors.RemoteCertificateNotAvailable));

            File.WriteAllText(bundle, unrelatedCa.ExportCertificatePem());
            Assert.True(check(null!, impostor, null, SslPolicyErrors.RemoteCertificateChainErrors));
            Assert.False(check(null!, server, null, SslPolicyErrors.RemoteCertificateChainErrors));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(bundle)!, true);
        }
    }

    [Fact]
    public void A_CA_bundle_without_certificates_is_refused()
    {
        var bundle = Path.Combine(Directory.CreateTempSubdirectory("ayrport-ca-").FullName, "ca.crt");
        File.WriteAllText(bundle, "not a certificate\n");
        try
        {
            Assert.Throws<InvalidOperationException>(() => ProcessorJobs.ClusterCaHandler(bundle));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(bundle)!, true);
        }
    }

    /// <summary>Kubernetes answers 403 for a full quota, which passes, and for a missing permission, which doesn't.</summary>
    [Fact]
    public async Task A_full_quota_is_a_wait_and_a_missing_permission_is_an_error()
    {
        const string Quota = """
            {"kind":"Status","status":"Failure","reason":"Forbidden","code":403,"message":"jobs.batch \"ayrport-1\" is forbidden: exceeded quota: ayrport-processor, requested: count/jobs.batch=1, used: count/jobs.batch=4, limited: count/jobs.batch=4"}
            """;
        const string Permission = """
            {"kind":"Status","status":"Failure","reason":"Forbidden","code":403,"message":"jobs.batch is forbidden: User \"system:serviceaccount:ayrport:worker\" cannot create resource \"jobs\" in API group \"batch\" in the namespace \"ayrport-process\""}
            """;

        Assert.False(await Create(HttpStatusCode.Forbidden, Quota));
        await Assert.ThrowsAsync<HttpRequestException>(() => Create(HttpStatusCode.Forbidden, Permission));
        Assert.True(await Create(HttpStatusCode.Created, "{}"));
        Assert.True(await Create(HttpStatusCode.Conflict, "{}"));

        static async Task<bool> Create(HttpStatusCode status, string body)
        {
            using var jobs = new ProcessorJobs(
                new ProcessingOptions { Namespace = "ayrport-process", Image = "processor", InstanceName = "t" },
                new Reply(status, body), new Uri("https://kubernetes.test"), _ => Task.FromResult("token"),
                NullLogger.Instance);
            return await jobs.CreateAsync("ayrport-1", [], CancellationToken.None);
        }
    }

    /// <summary>With the storage's addresses a Job looks up no name, so its network may be closed to DNS too.</summary>
    [Fact]
    public async Task A_job_knows_the_storages_addresses_when_they_are_set()
    {
        Assert.False((await PodAsync()).TryGetProperty("hostAliases", out _));

        var aliases = (await PodAsync("199.36.153.8", "199.36.153.9")).GetProperty("hostAliases").EnumerateArray().ToList();

        Assert.Equal(["199.36.153.8", "199.36.153.9"], aliases.Select(a => a.GetProperty("ip").GetString()));
        Assert.All(aliases, a => Assert.Equal("storage.googleapis.com", Assert.Single(a.GetProperty("hostnames").EnumerateArray()).GetString()));

        static async Task<JsonElement> PodAsync(params string[] addresses)
        {
            var reply = new Reply(HttpStatusCode.Created, "{}");
            using var jobs = new ProcessorJobs(
                new ProcessingOptions { Namespace = "ayrport-process", Image = "processor", InstanceName = "t", StorageAddresses = [.. addresses] },
                reply, new Uri("https://kubernetes.test"), _ => Task.FromResult("token"), NullLogger.Instance);
            await jobs.CreateAsync("ayrport-1", [], CancellationToken.None);
            return JsonSerializer.Deserialize<JsonElement>(reply.Sent!).GetProperty("spec").GetProperty("template").GetProperty("spec");
        }
    }

    private sealed class Reply(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? Sent { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private static X509Certificate2 Authority(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(1));
    }

    private static X509Certificate2 Issue(X509Certificate2 authority, string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256);
        var now = DateTimeOffset.UtcNow;
        return request.Create(authority, now.AddMinutes(-1), now.AddHours(1), RandomNumberGenerator.GetBytes(8));
    }
}
