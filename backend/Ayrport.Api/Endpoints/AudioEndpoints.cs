using Ayrport.Api.Auth;
using Ayrport.Api.Delivery;
using Ayrport.Api.Middleware;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Application.Delivery;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

/// <summary>The recordings of tracks: uploads and their progress for editors, byte ranges for listeners.</summary>
public static class AudioEndpoints
{
    public static void Map(WebApplication app)
    {
        var studio = app.MapGroup("/api/workspaces/{workspaceId}/games/{gameId:guid}/audio").RequireAuthorization();
        studio.MapPost("", UploadAsync).AllowKeys(AgentScopes.Write).LimitMediaUploads()
            .WithMetadata(new RequestSizeLimitAttribute(AudioArtifact.MaxInputBytes));
        studio.MapGet("/{audioId:guid}", async (string workspaceId, Guid gameId, Guid audioId, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
        {
            return await mediator.Send(new GetTrackStatusQuery(http.User.Subject(), workspaceId, gameId, audioId), ct)
                is { } track ? Results.Ok(track) : ApiProblems.NotFound();
        }).AllowKeys(AgentScopes.Read).LimitCatalog();
        studio.MapPost("/{audioId:guid}/clips", async (string workspaceId, Guid gameId, Guid audioId, CutSampleBody? body,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new CutSampleCommand(http.User.Subject(), workspaceId, gameId, audioId,
                body?.StartSeconds ?? 0, body?.DurationSeconds ?? 0, http.DraftOnly()), ct);
            return result.Outcome == TrackOutcome.Ok ? Results.Created((string?)null, result.Value) : Problem(result.Outcome);
        }).AllowKeys(AgentScopes.Write).LimitMediaUploads();
        studio.MapGet("/{audioId:guid}/stream", async (string workspaceId, Guid gameId, Guid audioId, HttpContext http,
            IMediator mediator, IDeliveryMeter meter, AudioStorage storage, CancellationToken ct) =>
            await mediator.Send(new OpenStudioTrackQuery(http.User.Subject(), workspaceId, gameId, audioId), ct)
                is { } track ? await SendAsync(track, audioId, http, meter, storage, ct) : ApiProblems.NotFound()).LimitMediaBytes();
        app.MapMethods("/api/works/{gameId:guid}/audio/{audioId:guid}", [HttpMethods.Get, HttpMethods.Head], StreamAsync)
            .LimitMediaBytes();
    }

    private sealed record CutSampleBody(int StartSeconds, int DurationSeconds);

    private static async Task<IResult> UploadAsync(string workspaceId, Guid gameId, HttpContext http,
        IMediator mediator, int? clipStartSeconds, int? clipDurationSeconds, CancellationToken ct)
    {
        Guid[] versions = [];
        if (http.Request.Headers.TryGetValue("X-Ayrport-Asset-Versions", out var field))
        {
            if (http.User.AgentId() != null || http.User.IsKey()) return ApiProblems.NotFound();
            versions = MediaUploadForm.ReadOrigins(field);
        }
        var result = await mediator.Send(new UploadTrackCommand(http.User.Subject(), workspaceId, gameId,
            http.Request.ContentType, http.Request.ContentLength, http.Request.Body, clipStartSeconds,
            clipDurationSeconds, http.DraftOnly(), versions), ct);
        return result.Outcome == TrackOutcome.Ok ? Results.Accepted(value: result.Value) : Problem(result.Outcome);
    }

    internal static IResult Problem(TrackOutcome outcome) => outcome switch
    {
        TrackOutcome.PublisherOffline => StudioProblems.For(StudioOutcome.PublisherOffline),
        TrackOutcome.PublishedGameEditForbidden => ApiProblems.PublishedGameEditForbidden(),
        TrackOutcome.InvalidClip => ApiProblems.Invalid("A sample has 5 to 30 whole seconds and ends before the recording does."),
        TrackOutcome.UnknownFormat => ApiProblems.Problem(415, "invalid-audio", "Choose an MP3 or PCM WAV file."),
        TrackOutcome.Empty => ApiProblems.Invalid("The recording is empty."),
        TrackOutcome.TooLarge => ApiProblems.Problem(413, "upload-too-large", "Track exceeds the upload limit."),
        TrackOutcome.StorageFull => ApiProblems.Problem(402, "storage-quota-exceeded",
            "The workspace storage limit has been reached."),
        TrackOutcome.Busy =>
            ApiProblems.Problem(409, "audio-in-progress", "Wait for the current recording to finish processing."),
        _ => ApiProblems.NotFound()
    };

    private static async Task<IResult> StreamAsync(Guid gameId, Guid audioId, HttpContext http, IMediator mediator,
        IDeliveryMeter meter, AudioStorage storage, CancellationToken ct)
    {
        var read = await mediator.Send(new OpenTrackQuery(NativeEndpoints.Request(http, gameId), audioId), ct);
        return read.Value is { } track ? await SendAsync(track, audioId, http, meter, storage, ct)
            : NativeEndpoints.Refused(read.Outcome, http);
    }

    private static async Task<IResult> SendAsync(OpenTrack track, Guid audioId, HttpContext http, IDeliveryMeter meter,
        AudioStorage storage, CancellationToken ct)
    {
        var (request, response, size) = (http.Request, http.Response, track.Bytes);
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.AcceptRanges = "bytes";
        long offset = 0, end = size - 1;
        var partial = request.Headers.ContainsKey("Range") && !request.Headers.ContainsKey("If-Range");
        if (partial)
        {
            if (ByteRange.Parse(request.Headers.Range.ToString(), size) is not { } range)
            {
                response.Headers.ContentRange = $"bytes */{size}";
                return Results.StatusCode(416);
            }
            (offset, end) = range;
            response.StatusCode = 206;
            response.Headers.ContentRange = $"bytes {offset}-{end}/{size}";
        }
        var count = end - offset + 1;
        response.ContentType = "audio/mpeg";
        response.ContentLength = count;
        if (HttpMethods.IsHead(request.Method)) return Results.Empty;

        // Read and count in small ranges, so seeking or stopping playback never counts the rest of the song.
        var buffer = new byte[Math.Min(256 * 1024, count)];
        while (offset <= end)
        {
            var length = (int)Math.Min(buffer.Length, end - offset + 1);
            await storage.ReadAsync(audioId, buffer, offset, length, ct);
            if (await meter.CountAsync(track.WorkspaceId, track.DeliveryLimitMb, http.User.Subject(), length, ct)
                is not DownloadRoom.Counted and var room)
            {
                if (response.HasStarted) { http.Abort(); return Results.Empty; }
                response.Headers.Remove("Content-Range");
                response.ContentLength = null;
                response.ContentType = null;
                return NativeEndpoints.Refused(room.Refusal(), http);
            }
            await response.Body.WriteAsync(buffer.AsMemory(0, length), ct);
            offset += length;
        }
        return Results.Empty;
    }
}
