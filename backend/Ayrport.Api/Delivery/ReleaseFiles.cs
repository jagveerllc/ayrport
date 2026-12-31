using Ayrport.Api.Endpoints;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Application.Delivery;
using MediatR;
using Microsoft.Extensions.Options;
using StringWithQualityHeaderValue = Microsoft.Net.Http.Headers.StringWithQualityHeaderValue;

namespace Ayrport.Api.Delivery;

/// <summary>
/// A release's files on a launch's own origin (GET and HEAD). The delivery handlers decide who may read what; this
/// keeps the HTTP part: the session cookie, the content headers, shared libraries, Brotli, Range, and sending exactly
/// the bytes that were counted as downloads of the workspace.
/// </summary>
public sealed class ReleaseFiles(WorkDeliverySettings delivery, IMediator mediator, SubjectRateLimits limits,
    IServiceProvider services, IOptions<StorageOptions> storageOptions)
{
    private bool InBucket => storageOptions.Value.Mode == StorageMode.Gcs;

    public async Task<IResult> SendAsync(string? filePath, HttpContext http, CancellationToken ct)
    {
        var session = WorkDeliveryEndpoints.SessionOf(http.Request, delivery);
        var found = await mediator.Send(new FindWorkFileSessionQuery(
            delivery.TryWorkHost(http.Request.Host.Host, out var launchId) ? launchId : null, filePath, session), ct);
        if (found.Outcome == DeliveryOutcome.Unavailable)
            return ApiProblems.Problem(503, "delivery-unavailable",
                "Playing is unavailable right now. Try again later.");
        if (found.Outcome != DeliveryOutcome.Ok)
            return ApiProblems.NotFound();
        var launch = found.Value!.Launch;
        // The route counts each launch; this counts the launch's player (or an anonymous launch's address) across
        // all their launches, before the access recheck, which asks Accounts.
        if (!limits.TryRequestFile(RateLimits.Partition(launch.Subject, http)))
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        var granted = await mediator.Send(new GetWorkFileQuery(found.Value), ct);
        if (granted.Outcome == DeliveryOutcome.FileUnavailable)
            return ApiProblems.Problem(503, "file-unavailable", "This file is unavailable right now. Try again later.");
        if (granted.Outcome != DeliveryOutcome.Ok)
            return ApiProblems.NotFound();
        var grant = granted.Value!;
        var file = grant.File;

        // A player's session in its last hour gets another two hours (at most twelve from its start): the same
        // token, its cookie sent again with the new expiry. Ayrport's worker keeps the token as it is.
        if (await mediator.Send(new RenewWorkSessionCommand(found.Value), ct) is { } renewed)
            http.Response.Cookies.Append(WorkDeliveryEndpoints.CookieName(delivery), session!,
                WorkDeliveryEndpoints.SessionCookieOptions(delivery, renewed));

        // Only after every normal session, access and inventory check. A redirect sends no release
        // bytes. HEAD, ranges, workers and failed cache fills retain normal private delivery and metering.
        if (SharedAddress(delivery, http.Request, file.Sha256, file.Bytes, file.Type) is { } shared &&
            await services.GetRequiredService<SharedLibraryStore>().EnsureAsync(grant, ct))
            return SharedCopy(http, shared);

        http.Response.Headers.AcceptRanges = "bytes";
        // The release's Brotli copy (ReleaseEncodings), for a whole-file request from a browser that accepts it;
        // a range is always of the file as stored. What is sent is what counts against the allowance.
        if (file.BrotliBytes is not null)
            http.Response.Headers.Vary = "Accept-Encoding";
        var encoded = file.BrotliBytes is not null && http.Request.Headers.Range.Count == 0 &&
            AcceptsBrotli(http.Request) &&
            (InBucket || File.Exists(WorkDeliveryConfig.LocalEncodedPath(services, grant.ReleaseId, grant.Path)));
        return await (encoded ? SendEncodedAsync(grant, http, ct) : SendStoredAsync(grant, http, ct)) ?? Results.Empty;
    }

    /// <summary>A refusal, or null when the answer is complete.</summary>
    private async Task<IResult?> SendEncodedAsync(WorkFileGrant grant, HttpContext http, CancellationToken ct)
    {
        var response = http.Response;
        var bytes = grant.File.BrotliBytes!.Value;
        if (HttpMethods.IsGet(http.Request.Method) &&
            await mediator.Send(new ReserveDeliveryCommand(grant, bytes), ct) is not DownloadRoom.Counted and var room)
            return ApiProblems.NoRoom(room, grant.Subject);
        response.Headers.ContentSecurityPolicy = delivery.ContentPolicy;
        response.Headers.ETag = $"\"{grant.File.Sha256}-{ReleaseEncodings.Brotli}\"";
        response.Headers.ContentEncoding = ReleaseEncodings.Brotli;
        response.ContentType = WorkHeaders.Answer(grant.File.Type);
        response.ContentLength = bytes;
        if (HttpMethods.IsHead(http.Request.Method)) return null;
        if (InBucket)
        {
            var storage = services.GetRequiredService<GcsWorkStorage>();
            await storage.DownloadAsync(storage.ReleaseBucket, ReleaseEncodings.ObjectKey(grant.ReleaseId, grant.Path),
                response.Body, ct);
        }
        else
            await response.SendFileAsync(WorkDeliveryConfig.LocalEncodedPath(services, grant.ReleaseId, grant.Path), 0,
                bytes, ct);
        return null;
    }

    private async Task<IResult?> SendStoredAsync(WorkFileGrant grant, HttpContext http, CancellationToken ct)
    {
        var response = http.Response;
        var file = grant.File;
        if (!ByteRange.TryRead(http, $"\"{file.Sha256}\"", file.Bytes, out var range))
            return Results.StatusCode(StatusCodes.Status416RangeNotSatisfiable);
        var bytes = range is { } part ? part.End - part.Start + 1 : file.Bytes;
        var head = HttpMethods.IsHead(http.Request.Method);
        if (!head && await mediator.Send(new ReserveDeliveryCommand(grant, bytes), ct) is not DownloadRoom.Counted and var room)
            return ApiProblems.NoRoom(room, grant.Subject);
        response.Headers.ContentSecurityPolicy = delivery.ContentPolicy;
        var (start, _) = ByteRange.Describe(response, WorkHeaders.Answer(file.Type), file.Bytes, range);
        if (head) return null;
        if (InBucket)
        {
            var storage = services.GetRequiredService<GcsWorkStorage>();
            await storage.DownloadAsync(storage.ReleaseBucket, GcsWorkStorage.ReleaseKey(grant.ReleaseId, grant.Path),
                response.Body, ct, range?.Start, range?.End);
        }
        else
            // Send the exact slice we metered; do not let a second range evaluator
            // turn a one-byte reservation into a full-file response.
            await response.SendFileAsync(WorkDeliveryConfig.LocalPath(services, grant.ReleaseId, grant.Path), start, bytes, ct);
        return null;
    }

    /// <summary>Where every work gets this file, if the operator approved that and the request can follow a redirect.</summary>
    internal static string? SharedAddress(WorkDeliverySettings delivery, HttpRequest request, string sha256, long bytes, string type) =>
        delivery.RedirectSharedLibraries && delivery.SharedLibraries.TryGetValue(sha256, out var pin) &&
        HttpMethods.IsGet(request.Method) && !request.Headers.ContainsKey("Range") &&
        request.Headers["Sec-Fetch-Mode"].ToString() is not ("same-origin" or "navigate") &&
        request.Headers["Sec-Fetch-Dest"].ToString() is "" or "empty" or "script" &&
        bytes is > 0 and <= SharedLibraryStore.MaxBytes && pin.MatchesType(type) ? delivery.SharedOrigin + pin.Path : null;

    /// <summary>Sends the request there. The worker's has a header of ours, with which a browser doesn't follow to another address by itself.</summary>
    internal static IResult SharedCopy(HttpContext http, string address)
    {
        if (!http.Request.Headers.ContainsKey(WorkDeliveryEndpoints.SessionHeader)) return Results.Redirect(address);
        http.Response.Headers["Ayrport-At"] = address;
        return Results.NoContent();
    }

    /// <summary>The request's <c>Accept-Encoding</c> lists <c>br</c> with a quality above zero.</summary>
    public static bool AcceptsBrotli(HttpRequest request) =>
        StringWithQualityHeaderValue.TryParseList(request.Headers.AcceptEncoding, out var codings) &&
        codings.Any(coding => string.Equals(coding.Value.Value, ReleaseEncodings.Brotli,
            StringComparison.OrdinalIgnoreCase) && (coding.Quality ?? 1) > 0);
}
