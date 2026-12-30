using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Jagveer.Platform.Runtime.SignIn;

namespace Ayrport.Api.Delivery;

/// <summary>The API sends one immutable, authorized input to a configured build gateway.
/// It never starts a compiler, accepts a destination from a project or extracts an output archive.</summary>
internal static class ManagedBuild
{
    private const long MaxBytes = 128 * 1024 * 1024;
    private static readonly SemaphoreSlim Slots = new(2, 2);
    public const string Client = "artifact-builder";

    private static Uri? Gateway(IConfiguration config) =>
        Uri.TryCreate(config["ArtifactBuilds:Gateway"], UriKind.Absolute, out var destination) &&
        destination.Scheme == "https" && destination.UserInfo == "" && destination.Query == "" &&
        destination.Fragment == "" && destination.AbsolutePath.EndsWith('/') &&
        !string.IsNullOrWhiteSpace(config["ArtifactBuilds:Token"]) ? destination : null;

    public static bool Enabled(IConfiguration config) => Gateway(config) != null;

    public static async Task<IResult> CompileAsync(string workspaceId, Guid gameId, ArtifactTests.Start body,
        HttpContext http, DraftAccess access, IDraftStore drafts, IDraftFiles files, IConfiguration config,
        IHttpClientFactory clients, TimeProvider clock, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        if (Gateway(config) is not { } gateway || http.User.AgentId() != null || http.User.IsKey() ||
            http.User.Subject() is not { } subject || !ArtifactTests.Allowed(http.RequestServices, workspaceId, subject) ||
            await access.OpenAsync(workspaceId, gameId, subject, ct) is not { IsHidden: false, Kind: PublicationKinds.Game })
            return ApiProblems.NotFound();
        var snapshot = await drafts.FindAsync(gameId, ct);
        if (snapshot?.Draft is not { } draft || draft.Revision != body.Revision ||
            snapshot.ReleaseRevision.ToString(CultureInfo.InvariantCulture) != body.ReleaseRevision ||
            draft.ReleaseRevision != body.ReleaseRevision) return Changed();
        var recipe = ArtifactProject.CompilerFor(draft.Content);
        if (recipe is not ("web-v1" or "godot-v1") || !ArtifactProject.MatchesFiles(draft.Content, draft.Files))
            return ApiProblems.Invalid("Check the recipe, entry point and source assets.");
        if (!await Slots.WaitAsync(0, ct)) return Busy();
        async Task<bool> CurrentAsync(CancellationToken token) =>
            (await drafts.StateAsync(gameId, token)).Matches(body.Revision, snapshot.ReleaseRevision) &&
            await access.OpenAsync(workspaceId, gameId, subject, token) is { IsHidden: false };

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(4));
            var token = timeout.Token;
            await using var input = Scratch();
            using (var archive = new ZipArchive(input, ZipArchiveMode.Create, true))
            {
                foreach (var file in draft.Content.GetProperty("files").EnumerateArray())
                {
                    var path = file.GetProperty("path").GetString()!;
                    if (path.StartsWith("dist/", StringComparison.OrdinalIgnoreCase)) continue;
                    await using var entry = archive.CreateEntry(path, CompressionLevel.NoCompression).Open();
                    if (file.TryGetProperty("text", out var text))
                        await entry.WriteAsync(Encoding.UTF8.GetBytes(text.GetString()!), token);
                    else
                    {
                        var hash = file.GetProperty("sha256").GetString()!;
                        if (await drafts.FileAsync(gameId, hash, clock.GetUtcNow(), token)
                            is not { Bytes: > 0 and <= WorkDrafts.MaxFileBytes } asset) return Changed();
                        var data = new byte[checked((int)asset.Bytes)];
                        using var buffer = new MemoryStream(data);
                        await files.CopyAsync(asset.Id, buffer, token);
                        if (buffer.Position != asset.Bytes || Convert.ToHexStringLower(SHA256.HashData(data)) != hash)
                            return Changed();
                        await entry.WriteAsync(data, token);
                    }
                    if (input.Length > MaxBytes) return ApiProblems.Invalid("The source archive exceeds 128 MiB.");
                }
            }
            if (input.Length > MaxBytes) return ApiProblems.Invalid("The source archive exceeds 128 MiB.");
            input.Position = 0;
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(gateway, recipe));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config["ArtifactBuilds:Token"]);
            request.Content = new StreamContent(input);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            using var client = clients.CreateClient(Client);
            if (!await CurrentAsync(token)) return Changed();
            using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (reply.StatusCode == System.Net.HttpStatusCode.TooManyRequests) return Busy();
            if (!reply.IsSuccessStatusCode || reply.Content.Headers.ContentType?.MediaType != "application/zip" ||
                reply.Content.Headers.ContentLength is not (> 0 and <= MaxBytes)) return Failed();
            if (!await CurrentAsync(token)) return Changed();
            http.Response.ContentType = "application/zip";
            http.Response.Headers.ContentDisposition = "attachment; filename=build.zip";
            http.Response.ContentLength = reply.Content.Headers.ContentLength;
            await reply.Content.CopyToAsync(http.Response.Body, token);
            return Results.Empty;
        }
        catch (Exception error) when (!http.Response.HasStarted && !ct.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or IOException) { return Failed(); }
        finally { Slots.Release(); }
    }

    private static FileStream Scratch()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None, BufferSize = 65536,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), options);
    }
    private static IResult Busy() => ApiProblems.Problem(429, "build-busy", "The builders are busy. Try again shortly.");
    private static IResult Changed() => ApiProblems.Problem(409, "draft-conflict", "The project changed. Test the latest draft.");
    private static IResult Failed() => ApiProblems.Problem(422, "build-failed", "The build failed. Check your project and try again.");
}
