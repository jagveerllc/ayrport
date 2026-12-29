using Ayrport.Api.Endpoints;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Application.Delivery;
using MediatR;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;
using StringWithQualityHeaderValue = Microsoft.Net.Http.Headers.StringWithQualityHeaderValue;

namespace Ayrport.Api.Delivery;

/// <summary>
/// A release's files on a launch's own origin (GET and HEAD). The delivery handlers decide who may read what; this
/// keeps the HTTP part: the session cookie, the content headers, shared libraries, Brotli, Range, and sending exactly
/// the bytes that were counted as downloads of the workspace.
/// </summary>
public sealed class ReleaseFiles(GameDeliverySettings delivery, IMediator mediator, SubjectRateLimits limits,
    IServiceProvider services, IOptions<StorageOptions> storageOptions)
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    private bool InBucket => storageOptions.Value.Mode == StorageMode.Gcs;

    public async Task<IResult> SendAsync(string? filePath, HttpContext http, CancellationToken ct)
    {
        Guid? host = delivery.TryGameHost(http.Request.Host.Host, out var launchId) ? launchId : null;
        var gamelet = http.Request.Cookies[GameletLaunchEndpoints.Cookie(delivery)];
        var session = http.Request.Cookies[GameDeliveryEndpoints.CookieName(delivery)];
        var found = gamelet != null
            ? await mediator.Send(new FindProjectFileSession(host, filePath, gamelet), ct)
            : await mediator.Send(new FindGameFileSessionQuery(host, filePath, session), ct);
        if (found.Outcome == DeliveryOutcome.Unavailable)
            return ApiProblems.Problem(503, "delivery-unavailable",
                "Playing is unavailable right now. Try again later.");
        if (found.Outcome != DeliveryOutcome.Ok)
            return ApiProblems.NotFound();
        var launch = found.Value!.Launch;
        // The route counts each launch; this counts the launch's player (or an anonymous launch's address) across
        // all their launches, before the access recheck, which is a control-plane call with a control plane.
        if (!limits.TryRequestFile(RateLimits.Partition(launch.Subject, http)))
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        var granted = await mediator.Send(new GetGameFileQuery(found.Value), ct);
        if (granted.Outcome == DeliveryOutcome.FileUnavailable)
            return ApiProblems.Problem(503, "file-unavailable", "This file is unavailable right now. Try again later.");
        if (granted.Outcome != DeliveryOutcome.Ok)
            return ApiProblems.NotFound();
        var file = granted.Value!;

        // A player's session in its last hour gets another two hours (at most twelve from its start): the same
        // token, its cookie sent again with the new expiry.
        if (gamelet == null && await mediator.Send(new RenewGameSessionCommand(found.Value), ct) is { } renewed)
            http.Response.Cookies.Append(GameDeliveryEndpoints.CookieName(delivery), session!,
                GameDeliveryEndpoints.SessionCookieOptions(delivery, renewed));
        LaunchPages.Protect(http);
        http.Response.Headers.ContentSecurityPolicy = delivery.ContentPolicy;
        http.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";

        // Only after every normal session, access and inventory check. A redirect sends no release
        // bytes. HEAD, ranges, workers and failed cache fills retain normal private delivery and metering.
        if (delivery.RedirectSharedLibraries && delivery.SharedLibraries.TryGetValue(file.Sha256, out var pin) &&
            CanShare(http.Request, file, pin) &&
            await services.GetRequiredService<SharedLibraryStore>().EnsureAsync(file, ct))
            return Results.Redirect(delivery.SharedOrigin + pin.Path);

        http.Response.Headers.AcceptRanges = "bytes";
        // The release's Brotli copy (ReleaseEncodings), for a whole-file request from a browser that accepts it;
        // a range is always of the file as stored. What is sent is what counts against the allowance.
        if (file.BrotliBytes is not null)
            http.Response.Headers.Vary = "Accept-Encoding";
        var encoded = file.BrotliBytes is not null && http.Request.Headers.Range.Count == 0 &&
            AcceptsBrotli(http.Request) &&
            (InBucket || File.Exists(GameDeliveryConfig.LocalEncodedPath(services, file.ReleaseId, file.Path)));
        var (refusal, whole) = encoded ? await SendEncodedAsync(file, http, ct) : await SendStoredAsync(file, http, ct);
        if (refusal is not null) return refusal;

        // The document reached the browser: a gamelet's or a player's launch has started.
        if (whole && found.Value.Path == "index.html")
        {
            if (gamelet != null)
                await mediator.Send(new MarkProjectServed(launchId), ct);
            else if (launch is { Subject: not null, Preview: false })
                await mediator.Send(new MarkGameServed(launchId), ct);
        }
        return Results.Empty;
    }

    /// <summary>A refusal, or whether the whole file was sent (never for HEAD or a range).</summary>
    private async Task<(IResult? Refusal, bool Whole)> SendEncodedAsync(GameFileGrant file, HttpContext http,
        CancellationToken ct)
    {
        var response = http.Response;
        var bytes = file.BrotliBytes!.Value;
        response.Headers.ETag = $"\"{file.Sha256}-{ReleaseEncodings.Brotli}\"";
        response.Headers.ContentEncoding = ReleaseEncodings.Brotli;
        response.ContentType = ContentType(file.Path);
        response.ContentLength = bytes;
        if (HttpMethods.IsHead(http.Request.Method)) return (null, false);
        if (await mediator.Send(new ReserveDeliveryCommand(file, bytes), ct) is not DownloadRoom.Counted and var room)
        {
            response.Headers.Remove("Content-Encoding");
            response.ContentLength = null;
            return (ApiProblems.NoRoom(room, file.Subject), false);
        }
        if (InBucket)
        {
            var storage = services.GetRequiredService<GcsGameStorage>();
            await storage.DownloadAsync(storage.ReleaseBucket, ReleaseEncodings.ObjectKey(file.ReleaseId, file.Path),
                response.Body, ct);
        }
        else
            await response.SendFileAsync(GameDeliveryConfig.LocalEncodedPath(services, file.ReleaseId, file.Path), 0,
                bytes, ct);
        return (null, true);
    }

    private async Task<(IResult? Refusal, bool Whole)> SendStoredAsync(GameFileGrant file, HttpContext http,
        CancellationToken ct)
    {
        var response = http.Response;
        var etag = '"' + file.Sha256 + '"';
        response.Headers.ETag = etag;
        // Files are immutable and have a strong digest validator. We do not emit a
        // Last-Modified validator, so dates, weak tags and stale tags require a full body.
        var ifRange = http.Request.Headers.IfRange.ToString();
        var wanted = ifRange.Length > 0 && !string.Equals(ifRange, etag, StringComparison.Ordinal)
            ? "" : http.Request.Headers.Range.ToString();
        (long Start, long End)? range = null;
        if (wanted.Length > 0)
        {
            range = ByteRange.Parse(wanted, file.Bytes);
            if (range is null)
            {
                response.Headers.ContentRange = $"bytes */{file.Bytes}";
                return (Results.StatusCode(StatusCodes.Status416RangeNotSatisfiable), false);
            }
        }
        var bytes = range is { } part ? part.End - part.Start + 1 : file.Bytes;
        var head = HttpMethods.IsHead(http.Request.Method);
        if (!head && await mediator.Send(new ReserveDeliveryCommand(file, bytes), ct) is not DownloadRoom.Counted and var room)
            return (ApiProblems.NoRoom(room, file.Subject), false);
        response.StatusCode = range is null ? StatusCodes.Status200OK : StatusCodes.Status206PartialContent;
        response.ContentType = ContentType(file.Path);
        response.ContentLength = bytes;
        if (range is not null)
            response.Headers.ContentRange = $"bytes {range.Value.Start}-{range.Value.End}/{file.Bytes}";
        if (head) return (null, false);
        if (InBucket)
        {
            var storage = services.GetRequiredService<GcsGameStorage>();
            await storage.DownloadAsync(storage.ReleaseBucket, GcsGameStorage.ReleaseKey(file.ReleaseId, file.Path),
                response.Body, ct, range?.Start, range?.End);
        }
        else
            // Send the exact slice we metered; do not let a second range evaluator
            // turn a one-byte reservation into a full-file response.
            await response.SendFileAsync(GameDeliveryConfig.LocalPath(services, file.ReleaseId, file.Path),
                range?.Start ?? 0, bytes, ct);
        return (null, range is null);
    }

    private static string ContentType(string path) =>
        !path.EndsWith(".pck", StringComparison.OrdinalIgnoreCase) && ContentTypes.TryGetContentType(path, out var type)
            ? type : "application/octet-stream";

    private static bool CanShare(HttpRequest request, GameFileGrant file, SharedLibraryOptions pin) =>
        HttpMethods.IsGet(request.Method) && !request.Headers.ContainsKey("Range") &&
        request.Headers["Sec-Fetch-Mode"].ToString() is not ("same-origin" or "navigate") &&
        request.Headers["Sec-Fetch-Dest"].ToString() is "" or "empty" or "script" &&
        file.Bytes is > 0 and <= SharedLibraryStore.MaxBytes && pin.MatchesType(file.Path);

    /// <summary>The request's <c>Accept-Encoding</c> lists <c>br</c> with a quality above zero.</summary>
    public static bool AcceptsBrotli(HttpRequest request) =>
        StringWithQualityHeaderValue.TryParseList(request.Headers.AcceptEncoding, out var codings) &&
        codings.Any(coding => string.Equals(coding.Value.Value, ReleaseEncodings.Brotli,
            StringComparison.OrdinalIgnoreCase) && (coding.Quality ?? 1) > 0);
}
