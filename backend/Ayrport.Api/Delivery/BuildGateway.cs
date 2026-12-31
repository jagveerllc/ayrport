using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Works;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Api.Delivery;

/// <summary>
/// The isolated workers that build and play projects (<c>deploy/artifact-builds</c>), behind one fixed address. A project never says where
/// something is sent, and what comes back is as untrusted as the project.
/// </summary>
internal sealed class BuildGateway(IConfiguration config, IHttpClientFactory clients)
{
    public const string Client = "artifact-builder";
    public const long MaxBytes = 128 * 1024 * 1024;

    private readonly Uri? address = Address(config);

    public bool Enabled => address is not null;

    internal static Uri? Address(IConfiguration config) =>
        Uri.TryCreate(config["ArtifactBuilds:Gateway"], UriKind.Absolute, out var destination) &&
        destination.Scheme == "https" && destination.UserInfo == "" && destination.Query == "" &&
        destination.Fragment == "" && destination.AbsolutePath.EndsWith('/') &&
        !string.IsNullOrWhiteSpace(config["ArtifactBuilds:Token"]) ? destination : null;

    /// <summary>The answer without its body, which the caller reads. 429 while the workers are busy.</summary>
    /// <param name="input">A ZIP file without compression.</param>
    public async Task<HttpResponseMessage> SendAsync(string recipe, Stream input, CancellationToken ct)
    {
        input.Position = 0;
        // Not disposed, which would close the input: the caller may have to send it again.
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(address!, recipe)) { Content = new StreamContent(input) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config["ArtifactBuilds:Token"]);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        using var client = clients.CreateClient(Client);
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    public static bool IsArchive(HttpResponseMessage reply) => reply is
    {
        IsSuccessStatusCode: true, Content.Headers: { ContentType.MediaType: "application/zip", ContentLength: > 0 and <= MaxBytes }
    };

    /// <summary>An empty file of its own, which goes when it is closed.</summary>
    public static FileStream Scratch()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None, BufferSize = 65536,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), options);
    }
}

/// <summary>Puts files of a project together for a worker.</summary>
internal sealed class BuildInput(IDraftStore drafts, IDraftFiles files, TimeProvider clock)
{
    /// <summary>False: a file isn't there any more.</summary>
    /// <param name="project">As in the project, each with its text or its SHA-256.</param>
    /// <exception cref="RuleException">They are too large together.</exception>
    public async Task<bool> WriteAsync(Stream input, Guid workId, IEnumerable<(string Name, JsonElement File)> project, CancellationToken ct)
    {
        using (var archive = new ZipArchive(input, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, file) in project)
            {
                await using var entry = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
                if (file.TryGetProperty("text", out var text)) await entry.WriteAsync(Encoding.UTF8.GetBytes(text.GetString()!), ct);
                else
                {
                    var hash = file.GetProperty("sha256").GetString()!;
                    if (await drafts.FileAsync(workId, hash, clock.GetUtcNow(), ct) is not { Bytes: > 0 and <= WorkDrafts.MaxFileBytes } asset) return false;
                    var data = new byte[checked((int)asset.Bytes)];
                    using var buffer = new MemoryStream(data);
                    await files.CopyAsync(asset.Id, buffer, ct);
                    if (buffer.Position != asset.Bytes || Convert.ToHexStringLower(SHA256.HashData(data)) != hash) return false;
                    await entry.WriteAsync(data, ct);
                }
                CheckSize();
            }
        CheckSize();
        return true;

        void CheckSize()
        {
            if (input.Length > BuildGateway.MaxBytes) throw new RuleException(400, "The source archive exceeds 128 MiB.");
        }
    }
}
