using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.Delivery;

/// <summary>Only for authenticated test sessions on a fresh origin. No release, play or player state is created.</summary>
internal static class ArtifactTestFiles
{
    // Even a one-byte range checks the binary digest. At most 2 x 64 MiB are held per process.
    private static readonly ConcurrencyLimiter BinaryReads = CreateBinaryQueue();
    internal static ConcurrencyLimiter CreateBinaryQueue() => new(new ConcurrencyLimiterOptions
    {
        PermitLimit = 2, QueueLimit = 32, QueueProcessingOrder = QueueProcessingOrder.OldestFirst
    });

    internal static bool MayRead(HttpRequest request, string path) =>
        (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) &&
        !request.Headers.ContainsKey("Service-Worker") &&
        request.Headers["Sec-Fetch-Dest"].ToString() is not ("serviceworker" or "worker" or "sharedworker") &&
        !path.StartsWith("__", StringComparison.Ordinal) &&
        GamePackageInspector.ReservedPath([path]) is null;

    internal static bool Current(DraftSnapshot? snapshot, Guid revision, long releaseRevision) =>
        snapshot?.Draft is { } draft && snapshot.ReleaseRevision == releaseRevision && draft.Revision == revision &&
        draft.ReleaseRevision == releaseRevision.ToString(CultureInfo.InvariantCulture) &&
        ArtifactOutput.Ready(draft.Content) &&
        ArtifactProject.MatchesFiles(draft.Content, draft.Files);

    public static async Task ServeAsync(HttpContext http, GameDeliverySettings delivery, ArtifactTestRecord run,
        CancellationToken ct)
    {
        LaunchPages.Protect(http);
        var response = http.Response;
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        response.Headers.ContentSecurityPolicy = $"default-src 'none'; frame-ancestors {delivery.AppOrigin}; " +
            "script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; " +
            "connect-src 'self' data: blob:; media-src 'self' data: blob:; img-src 'self' data: blob:; " +
            "font-src 'self' data:; worker-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none'; " +
            "object-src 'none'; sandbox allow-scripts allow-same-origin";

        response.StatusCode = StatusCodes.Status404NotFound;
        if (http.Request.Path.Value is not { Length: > 0 } raw || raw[0] != '/') return;
        var path = raw == "/" ? GamePackageManifest.EntryPoint : raw[1..];
        if (!MayRead(http.Request, path)) return;

        var drafts = http.RequestServices.GetRequiredService<IDraftStore>();
        var snapshot = await drafts.FindAsync(run.GameId, ct);
        if (!Current(snapshot, run.Revision, run.ReleaseRevision)) return;
        var source = ArtifactOutput.Files(snapshot!.Draft!.Content)
            .FirstOrDefault(entry => entry.Path == path).File;
        var clock = http.RequestServices.GetRequiredService<TimeProvider>();
        if (clock.GetUtcNow() >= run.ExpiresAt) return;

        var mime = ArtifactMime.For(path);
        if (source.ValueKind == JsonValueKind.Undefined && path != GamePackageManifest.FileName) return;
        if (source.ValueKind == JsonValueKind.Undefined || !source.TryGetProperty("sha256", out var digest))
        {
            var text = source.ValueKind == JsonValueKind.Undefined
                ? ArtifactOutput.DefaultManifest : source.GetProperty("text").GetString()!;
            if (!Head(http, mime, Encoding.UTF8.GetByteCount(text)))
                await SendAsync(http, mime, Encoding.UTF8.GetBytes(text));
            return;
        }

        var hash = digest.GetString()!;
        var blobs = http.RequestServices.GetRequiredService<IDraftFiles>();
        if (!blobs.Enabled || await drafts.FileAsync(run.GameId, hash, clock.GetUtcNow(), ct)
            is not { Bytes: > 0 and <= WorkDrafts.MaxFileBytes } file || clock.GetUtcNow() >= run.ExpiresAt) return;
        if (Head(http, mime, file.Bytes)) return;
        // Browsers request a group of images and audio ranges in parallel. Bound the
        // backlog and hold a permit until streaming finishes so slow readers cannot exhaust memory.
        using var permit = await BinaryReads.AcquireAsync(1, ct);
        if (!permit.IsAcquired)
        {
            response.StatusCode = StatusCodes.Status429TooManyRequests;
            response.Headers.RetryAfter = "1";
            return;
        }
        if (clock.GetUtcNow() >= run.ExpiresAt) return;
        var bytes = new byte[checked((int)file.Bytes)];
        using var destination = new MemoryStream(bytes);
        await blobs.CopyAsync(file.Id, destination, ct);
        if (destination.Position != file.Bytes || Convert.ToHexStringLower(SHA256.HashData(bytes)) != hash) return;

        // The queue and the storage read both give an editor time to change or cancel
        // a test. An old request may no longer serve even an otherwise valid blob.
        var services = http.RequestServices;
        if (!ArtifactTests.Allowed(services, run.WorkspaceId, run.Subject) ||
            await services.GetRequiredService<DraftAccess>().OpenAsync(run.WorkspaceId, run.GameId, run.Subject, ct)
                is not { IsHidden: false, Kind: PublicationKinds.Game } ||
            !(await drafts.StateAsync(run.GameId, ct)).Matches(run.Revision, run.ReleaseRevision) ||
            !await services.GetRequiredService<AyrportDbContext>().ArtifactTests
                .AnyAsync(t => t.Id == run.Id && t.SessionHash == run.SessionHash, ct) ||
            clock.GetUtcNow() >= run.ExpiresAt) return;
        await SendAsync(http, mime, bytes);
    }

    internal static bool Head(HttpContext http, string mime, long bytes)
    {
        if (!HttpMethods.IsHead(http.Request.Method)) return false;
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = mime;
        http.Response.ContentLength = bytes;
        http.Response.Headers.AcceptRanges = "bytes";
        return true;
    }

    private static Task SendAsync(HttpContext http, string mime, byte[] bytes)
    {
        http.Response.StatusCode = StatusCodes.Status200OK;
        return Results.File(bytes, mime, enableRangeProcessing: true).ExecuteAsync(http);
    }
}
