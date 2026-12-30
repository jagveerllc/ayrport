using System.Security.Cryptography;
using Ayrport.Api.Auth;
using Ayrport.Api.Middleware;
using Ayrport.Api.Startup;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

public sealed record UpdateGameMediaBody(string? AltText, string? Caption, string? Kind);
public sealed record ReorderGameMediaBody(IReadOnlyList<Guid>? MediaIds);

/// <summary>
/// Game media: the studio's upload, list, edit, order and delete routes, and the player and studio
/// byte routes. The logic is in the Application handlers; this maps their outcomes.
/// </summary>
public static class GameMediaEndpoints
{
    private static readonly string[] GetOrHead = [HttpMethods.Get, HttpMethods.Head];

    public static void MapGameMediaEndpoints(this WebApplication app)
    {
        var studio = app.MapGroup("/api/workspaces/{workspaceId}/games/{gameId:guid}/media").RequireAuthorization();

        studio.MapGet("", async (string workspaceId, Guid gameId, HttpContext http, IMediator mediator,
            CancellationToken ct) => Studio(http, await mediator.Send(
                new ListStudioMediaQuery(http.User.Subject(), workspaceId, gameId), ct))).AllowKeys(AgentScopes.Read);

        studio.MapPost("", UploadAsync)
            .AllowKeys(AgentScopes.Write)
            .WithMetadata(new RequestSizeLimitAttribute(GameMediaLimits.MaxBytes + MediaUploadForm.FormOverheadBytes))
            .LimitMediaUploads();

        studio.MapGet("/{mediaId:guid}", async (string workspaceId, Guid gameId, Guid mediaId, HttpContext http,
            IMediator mediator, CancellationToken ct) => Studio(http, await mediator.Send(
                new GetStudioMediaQuery(http.User.Subject(), workspaceId, gameId, mediaId), ct))).AllowKeys(AgentScopes.Read);

        studio.MapPatch("/{mediaId:guid}", async (string workspaceId, Guid gameId, Guid mediaId,
            UpdateGameMediaBody? body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            if (body is null)
                return ApiProblems.Invalid("Send altText and caption.");
            return Studio(http, await mediator.Send(new UpdateGameMediaCommand(http.User.Subject(), workspaceId,
                gameId, mediaId, body.AltText, body.Caption, body.Kind, http.DraftOnly()), ct));
        }).AllowKeys(AgentScopes.Write).LimitEdits();

        studio.MapPut("/order", async (string workspaceId, Guid gameId, ReorderGameMediaBody? body,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
            Studio(http, await mediator.Send(new ReorderGameMediaCommand(http.User.Subject(), workspaceId, gameId,
                body?.MediaIds, http.DraftOnly()), ct))).AllowKeys(AgentScopes.Write).LimitEdits();

        studio.MapDelete("/{mediaId:guid}", async (string workspaceId, Guid gameId, Guid mediaId, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new DeleteGameMediaCommand(http.User.Subject(), workspaceId, gameId,
                mediaId, http.DraftOnly()), ct);
            return result.Outcome == MediaOutcome.Ok ? Results.NoContent() : Problem(result);
        }).AllowKeys(AgentScopes.Write).LimitEdits();

        // The byte routes answer HEAD exactly as GET (the same access check and headers), without the bytes.
        studio.MapMethods("/{mediaId:guid}/{rendition}", GetOrHead, async (string workspaceId, Guid gameId,
            Guid mediaId, string rendition, HttpContext http, IMediator mediator, IGameMediaStorage storage,
            CancellationToken ct) => await ServeAsync(http, storage, await mediator.Send(new ReadGameMediaQuery(
                MediaReadRoute.Studio, http.User.Subject(), workspaceId, gameId, mediaId, rendition, false),
            ct), ct)).AllowKeys(AgentScopes.Read).LimitMediaBytes();

        // Anonymous callers too: the handler applies exactly the access of GET /api/games/{gameId}.
        app.MapMethods("/api/games/{gameId:guid}/media/{mediaId:guid}/{rendition}", GetOrHead, async (
            Guid gameId, Guid mediaId, string rendition, HttpContext http, IMediator mediator,
            IGameMediaStorage storage, CancellationToken ct) => await ServeAsync(http, storage, await mediator.Send(
                new ReadGameMediaQuery(MediaReadRoute.Player, http.User.Subject(), null, gameId, mediaId,
                    rendition, http.Request.Query["preview"] == "true"), ct), ct)).LimitMediaBytes();
    }

    private static async Task<IResult> UploadAsync(string workspaceId, Guid gameId, HttpContext http,
        IMediator mediator, CancellationToken ct)
    {
        MediaUploadForm.Upload form;
        try { form = await MediaUploadForm.ReadAsync(http.Request, GameMediaLimits.MaxBytes, ct); }
        catch (MediaUploadForm.TooLargeException)
        {
            return TooLarge();
        }
        catch (ArgumentException error) { return ApiProblems.Invalid(error.Message); }
        if (form.AssetVersionIds.Length > 0 && (http.User.AgentId() != null || http.User.IsKey()))
            return ApiProblems.NotFound();
        var result = await mediator.Send(new UploadGameMediaCommand(http.User.Subject(), workspaceId, gameId,
            form.Kind, form.AltText, form.Caption, form.Content, http.DraftOnly(), AssetVersionIds: form.AssetVersionIds), ct);
        if (result.Outcome != MediaOutcome.Ok)
            return Problem(result);
        return Results.Accepted($"/api/workspaces/{Uri.EscapeDataString(workspaceId)}/games/{gameId}/media/" +
            result.Value!.Id, result.Value);
    }

    private static IResult Studio<T>(HttpContext http, MediaResult<T> result)
    {
        if (result.Outcome != MediaOutcome.Ok)
            return Problem(result);
        return Results.Ok(result.Value);
    }

    /// <summary>
    /// Sends a rendition: <c>image/webp</c> or a verified <c>image/svg+xml</c> with <c>nosniff</c> and a strong ETag. Only an anonymous-playable
    /// game's bytes are cacheable publicly, for at most five minutes and never past the paid-through boundary. HEAD
    /// gets the same answer after the same access check, with the recorded length and without reading storage.
    /// </summary>
    internal static async Task<IResult> ServeAsync(HttpContext http, IGameMediaStorage storage,
        MediaResult<MediaReadGrant> result, CancellationToken ct)
    {
        var headers = http.Response.Headers;
        if (result.Outcome != MediaOutcome.Ok)
        {
            headers.CacheControl = "no-store";
            return Problem(result);
        }
        var grant = result.Value!;
        var etag = $"\"{grant.Rendition.Sha256}\"";
        headers.XContentTypeOptions = "nosniff";
        headers.ETag = etag;
        var mediaType = grant.Svg ? "image/svg+xml" : "image/webp";
        if (grant.Svg)
            headers.ContentSecurityPolicy = "sandbox; default-src 'none'; base-uri 'none'; frame-ancestors 'none'";
        if (grant.Public)
            headers.CacheControl = $"public, max-age={grant.MaxAgeSeconds}";
        else
        {
            headers.CacheControl = "private, no-store";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
        }
        if (Matches(http.Request.Headers.IfNoneMatch.ToString(), etag))
            return Results.StatusCode(StatusCodes.Status304NotModified);
        if (HttpMethods.IsHead(http.Request.Method))
        {
            http.Response.ContentType = mediaType;
            http.Response.ContentLength = grant.Rendition.Bytes;
            return Results.Empty;
        }
        if (!http.RequestServices.GetRequiredService<SubjectRateLimits>().TryLoadPicture(RateLimits.Caller(http), grant.Rendition.Bytes))
        {
            headers.CacheControl = "no-store";
            throw new RateLimitedException(TimeSpan.FromHours(1));
        }
        try
        {
            using var buffer = new MemoryStream((int)grant.Rendition.Bytes);
            await storage.CopyRenditionAsync(grant.MediaId, grant.Rendition.Name, buffer, ct, grant.Svg);
            if (buffer.Length != grant.Rendition.Bytes)
                throw new InvalidDataException("A stored rendition changed size.");
            var bytes = buffer.ToArray();
            if (grant.Svg && Convert.ToHexStringLower(SHA256.HashData(bytes)) != grant.Rendition.Sha256)
                throw new InvalidDataException("The stored vector differs from the verified document.");
            return Results.File(bytes, mediaType);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            Google.GoogleApiException)
        {
            headers.Remove("ETag");
            headers.CacheControl = "no-store";
            return ApiProblems.Problem(503, "media-unavailable", "Graphics are unavailable right now. Try again later.");
        }
    }

    private static bool Matches(string ifNoneMatch, string etag) =>
        ifNoneMatch.Length > 0 && ifNoneMatch.Split(',').Select(tag => tag.Trim()).Any(tag =>
            tag == "*" || tag == etag || tag == "W/" + etag);

    internal static IResult TooLarge() => ApiProblems.Problem(413, MediaRejectedException.TooLarge,
        $"Graphics can be at most {GameMediaLimits.MaxBytes / (1024 * 1024)} MiB.");

    internal static IResult Problem<T>(MediaResult<T> result) => result.Outcome switch
    {
        MediaOutcome.Forbidden => StudioProblems.For(StudioOutcome.Forbidden),
        MediaOutcome.PublishRequired => ApiProblems.PublishedGameEditForbidden(),
        MediaOutcome.PublisherOffline => StudioProblems.For(StudioOutcome.PublisherOffline),
        MediaOutcome.Unavailable => ApiProblems.Problem(503, "media-unavailable",
            "Graphics are unavailable right now. Try again later."),
        MediaOutcome.Hidden => StudioProblems.For(StudioOutcome.Hidden),
        MediaOutcome.LimitReached => ApiProblems.Problem(409, "media-limit-reached",
            "The gallery is full. Remove an unused file before uploading another."),
        MediaOutcome.UploadPending =>
            ApiProblems.Problem(409, "media-upload-pending",
                "The new logo is still being processed. Wait for it before uploading another."),
        MediaOutcome.Conflict => StudioProblems.For(StudioOutcome.Conflict),
        MediaOutcome.InvalidOrder =>
            ApiProblems.Invalid("The graphics changed in another session. Reload the page and try again."),
        MediaOutcome.Invalid => ApiProblems.Invalid(result.Message ?? "Something in this request isn't valid. Check it and try again."),
        MediaOutcome.Rejected => ApiProblems.Problem(result.Code switch
        {
            MediaRejectedException.TooLarge => 413,
            MediaRejectedException.Unsupported => 415,
            _ => 422
        }, result.Code ?? MediaRejectedException.Invalid,
            result.Message ?? "This graphic can't be used. Check the format and export it again."),
        _ => ApiProblems.NotFound()
    };
}
