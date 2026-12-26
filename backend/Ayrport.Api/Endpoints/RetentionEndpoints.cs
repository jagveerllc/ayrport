using System.IO.Compression;
using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Application.Retention;
using MediatR;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// The studio's side of the retention policy: the notice of what will be removed and when, and the
/// package download that is the editors' export. Both have the studio's access (Owners, Admins and Members of the
/// game's workspace, no publishing right needed) and live under <c>/api</c>, which game origins never reach.
/// </summary>
public static class RetentionEndpoints
{
    public static void MapRetentionEndpoints(this WebApplication app)
    {
        var studio = app.MapGroup("/api/workspaces/{workspaceId}/games/{gameId:guid}").RequireAuthorization();

        studio.MapGet("/retention", async (string workspaceId, Guid gameId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetGameRetentionQuery(http.User.Subject(), workspaceId, gameId), ct);
            if (result.Outcome != RetentionOutcome.Ok)
                return ApiProblems.NotFound();
            return Results.Ok(result.Value);
        });

        studio.MapGet("/releases/{releaseId:guid}/package", DownloadAsync).LimitPackageDownloads();
    }

    /// <summary>
    /// The release's validated files as a ZIP, streamed: the package as the processor accepted it, which can be
    /// uploaded again. Untrusted bytes on the app's origin, so only ever an attachment: <c>nosniff</c>, a sandbox CSP
    /// and no caching.
    /// </summary>
    private static async Task DownloadAsync(string workspaceId, Guid gameId, Guid releaseId, HttpContext http,
        IMediator mediator, IOptions<StorageOptions> storage, IServiceProvider services, IHostEnvironment environment,
        ILoggerFactory loggers, CancellationToken ct)
    {
        var result = await mediator.Send(new GetReleasePackageQuery(http.User.Subject(), workspaceId, gameId,
            releaseId), ct);
        if (result.Outcome != RetentionOutcome.Ok)
        {
            await ApiProblems.NotFound().ExecuteAsync(http);
            return;
        }
        var package = result.Value!;
        // Recorded paths passed the package checks when the release was made; refuse anything else regardless.
        if (!package.Files.All(file => PackagePath.IsSafe(file.Path)))
        {
            await ApiProblems.NotFound().ExecuteAsync(http);
            return;
        }
        var local = storage.Value.Mode == StorageMode.Local && environment.IsDevelopment();
        var paths = local ? services.GetRequiredService<StoragePaths>() : null;
        var gcs = storage.Value.Mode == StorageMode.Gcs ? services.GetRequiredService<IProcessingStorage>() : null;
        if ((paths is null && gcs is null) ||
            paths is not null && package.Files.Any(file => !File.Exists(LocalPath(paths, releaseId, file.Path))))
        {
            await ApiProblems.Problem(503, "package-unavailable",
                "This package can't be read right now. Try again later.")
                .ExecuteAsync(http);
            return;
        }

        var headers = http.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers.ContentDisposition =
            $"attachment; filename=\"{package.GameSlug}-{releaseId.ToString("N")[..12]}.zip\"";
        http.Response.ContentType = "application/zip";
        var body = new DeferredSyncWriteStream(http.Response.Body);
        try
        {
            await using (var zip = await ZipArchive.CreateAsync(body, ZipArchiveMode.Create, leaveOpen: true,
                entryNameEncoding: null, ct))
                foreach (var file in package.Files)
                {
                    var entry = zip.CreateEntry(file.Path, CompressionLevel.Fastest);
                    await using var output = await entry.OpenAsync(ct);
                    if (paths is not null)
                    {
                        await using var input = new FileStream(LocalPath(paths, releaseId, file.Path),
                            FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
                        await input.CopyToAsync(output, ct);
                    }
                    else
                        await gcs!.DownloadAsync(gcs.ReleaseBucket,
                            GcsGameStorage.ReleaseKey(releaseId, file.Path), output, ct);
                }
            await body.FlushAsync(ct);
        }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The response has started: end it, so the browser reports a failed download rather than saving a
            // truncated ZIP as if it were whole.
            loggers.CreateLogger(typeof(RetentionEndpoints)).LogWarning(error,
                "The package of release {ReleaseId} failed while it was sent", releaseId);
            http.Abort();
        }
    }

    private static string LocalPath(StoragePaths paths, Guid releaseId, string path) =>
        Path.Combine(paths.Release(releaseId), path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// The response body for <see cref="ZipArchive"/>: its asynchronous writes go straight through, and the few bytes
    /// it writes synchronously (closing an entry's compressor) wait for the next asynchronous write or flush, so the
    /// server never has to allow synchronous I/O. Write-only and unseekable, so memory stays small.
    /// </summary>
    private sealed class DeferredSyncWriteStream(Stream inner) : Stream
    {
        private readonly MemoryStream pending = new();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => pending.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => pending.Write(buffer);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            await DrainAsync(cancellationToken);
            await inner.WriteAsync(buffer, cancellationToken);
        }

        public override void Flush() { }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await DrainAsync(cancellationToken);
            await inner.FlushAsync(cancellationToken);
        }

        private async Task DrainAsync(CancellationToken ct)
        {
            if (pending.Length == 0) return;
            await inner.WriteAsync(pending.GetBuffer().AsMemory(0, (int)pending.Length), ct);
            pending.SetLength(0);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
