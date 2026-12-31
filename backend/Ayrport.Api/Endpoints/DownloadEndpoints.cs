using Ayrport.Api.Auth;
using Ayrport.Api.Delivery;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Api.Workspaces;
using Ayrport.Application.Delivery;
using Ayrport.Format;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// Works to keep: the <c>.ayr</c> file of the active version for people, where its maker allows that, and of every version for the
/// title's editors. The handlers say who may have it; this sends it.
/// </summary>
public static class DownloadEndpoints
{
    public sealed record DownloadView(string Address, string Name, long Bytes, DateTimeOffset ExpiresAt);

    public static void MapDownloadEndpoints(this WebApplication app)
    {
        app.MapPost("/api/works/{workId:guid}/downloads", async (Guid workId, HttpContext http, ISender sender, CancellationToken ct) =>
            Answer(await sender.Send(new PrepareDownloadCommand(http.User.Subject(), workId), ct), http)).LimitPackageDownloads();

        app.MapPost("/api/workspaces/{workspaceId}/works/{workId:guid}/releases/{releaseId:guid}/downloads", async (string workspaceId,
            Guid workId, Guid releaseId, HttpContext http, ISender sender, CancellationToken ct) =>
            Answer(await sender.Send(new PrepareReleaseDownloadCommand(http.User.Subject(), workspaceId, workId, releaseId), ct), http))
            .RequireAuthorization().LimitPackageDownloads();

        app.MapMethods("/api/downloads/{token}", ["GET", "HEAD"], SendAsync).LimitDownloads()
            .WithMetadata(new PrivateInstanceMiddleware.TicketAdmits());

        app.MapGet("/api/works/{workId:guid}/license", async (Guid workId, HttpContext http, ISender sender, ReleaseStorage releases,
            CancellationToken ct) =>
        {
            if (await sender.Send(new GetLicenseTextQuery(http.User.Subject(), workId), ct) is not { } text) return ApiProblems.NotFound();
            Protect(http.Response.Headers);
            http.Response.ContentType = "text/plain; charset=utf-8";
            http.Response.ContentLength = text.Bytes;
            await releases.SendAsync(text.ReleaseId, text.Path, http.Response, 0, text.Bytes, ct);
            return Results.Empty;
        }).LimitPackageDownloads();
    }

    private static IResult Answer(DeliveryResult<PreparedDownload> result, HttpContext http) => result.Value is { } download
        ? Results.Ok(new DownloadView($"/api/downloads/{download.Token}", download.Name, download.Bytes, download.ExpiresAt))
        : WorkDeliveryEndpoints.Refuse(result, http);

    private static async Task<IResult> SendAsync(string token, HttpContext http, ISender sender, ReleaseStorage releases, CancellationToken ct)
    {
        var opened = await sender.Send(new OpenDownloadQuery(token), ct);
        if (opened.Value is not { } file) return WorkDeliveryEndpoints.Refuse(opened, http);
        var response = http.Response;
        // A version never changes, and each of its two files has a name of its own.
        if (!ByteRange.TryRead(http, $"\"{file.ReleaseId:N}-{Path.GetFileNameWithoutExtension(file.Path)}\"", file.Bytes, out var range))
            return Results.StatusCode(StatusCodes.Status416RangeNotSatisfiable);
        var bytes = range is { } part ? part.End - part.Start + 1 : file.Bytes;
        var head = HttpMethods.IsHead(http.Request.Method);
        if (!head && await sender.Send(new ReserveDeliveryCommand(file, bytes), ct) is not DownloadRoom.Counted and var room)
            return ApiProblems.NoRoom(room, file.Subject);
        // It is what somebody uploaded: always a file to keep, never a page of this origin.
        Protect(response.Headers);
        response.Headers.ContentDisposition = $"attachment; filename=\"{file.Name}\"";
        var (start, _) = ByteRange.Describe(response, AyrFile.MediaType, file.Bytes, range);
        if (!head) await releases.SendAsync(file.ReleaseId, file.Path, response, start, bytes, ct);
        return Results.Empty;
    }

    private static void Protect(IHeaderDictionary headers)
    {
        headers.CacheControl = "private, no-store";
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
    }
}
