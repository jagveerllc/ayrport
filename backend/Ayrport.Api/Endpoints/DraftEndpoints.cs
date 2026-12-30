using System.Text.Json;
using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

/// <summary><c>PUT /api/workspaces/{workspaceId}/games/{gameId}/draft</c>'s body.</summary>
public sealed record SaveDraftBody(JsonElement Content, Guid? ReleaseId, Guid? Revision, IReadOnlyList<string>? Files);

/// <summary>What people are writing in the Studio and no version has yet. Keys and assistants save versions.</summary>
public static class DraftEndpoints
{
    public static void Map(WebApplication app)
    {
        var draft = app.MapGroup("/api/workspaces/{workspaceId}/games/{gameId:guid}/draft").RequireAuthorization();
        draft.MapGet("", async (string workspaceId, Guid gameId, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetDraftQuery(http.User.Subject(), workspaceId, gameId), ct);
            return result.Outcome != DraftOutcome.Ok ? Problem(result.Outcome)
                : result.Value is { } found ? Results.Ok(found) : Results.NoContent();
        }).LimitEdits();
        draft.MapPut("", async (string workspaceId, Guid gameId, SaveDraftBody body, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new SaveDraftCommand(http.User.Subject(), workspaceId, gameId, body.Content,
                body.ReleaseId, body.Revision, body.Files), ct);
            return result.Outcome == DraftOutcome.Ok ? Results.Ok(result.Value) : Problem(result.Outcome);
        }).WithMetadata(new RequestSizeLimitAttribute(WorkDrafts.MaxBytes + 128 * 1024)).LimitDrafts();
        draft.MapDelete("", async (string workspaceId, Guid gameId, Guid? revision, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
            await mediator.Send(new DeleteDraftCommand(http.User.Subject(), workspaceId, gameId, revision), ct) is var outcome &&
            outcome == DraftOutcome.Ok ? Results.NoContent() : Problem(outcome)).LimitDrafts();
        draft.MapPut("/files/{sha256}", async (string workspaceId, Guid gameId, string sha256, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
        {
            var outcome = await mediator.Send(new SaveDraftFileCommand(http.User.Subject(), workspaceId, gameId, sha256,
                http.Request.ContentLength, http.Request.Body), ct);
            return outcome switch
            {
                DraftOutcome.Ok => Results.NoContent(),
                DraftOutcome.Invalid => ApiProblems.Invalid(
                    "Send the file with its Content-Length, to the address with its SHA-256."),
                _ => Problem(outcome)
            };
        }).WithMetadata(new RequestSizeLimitAttribute(WorkDrafts.MaxFileBytes)).LimitDrafts();
        draft.MapGet("/files/{sha256}", ReadFileAsync).LimitMediaBytes();
    }

    private static async Task<IResult> ReadFileAsync(string workspaceId, Guid gameId, string sha256, HttpContext http,
        IMediator mediator, IDraftFiles files, CancellationToken ct)
    {
        if (await mediator.Send(new ReadDraftFileQuery(http.User.Subject(), workspaceId, gameId, sha256), ct) is not { } file)
            return ApiProblems.NotFound();
        // It is what somebody uploaded, so it is a download and never a page or a picture of this origin.
        var headers = http.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers.ContentDisposition = "attachment";
        http.Response.ContentType = "application/octet-stream";
        http.Response.ContentLength = file.Bytes;
        await files.CopyAsync(file.Id, http.Response.Body, ct);
        return Results.Empty;
    }

    private static IResult Problem(DraftOutcome outcome) => outcome switch
    {
        DraftOutcome.Conflict => ApiProblems.Problem(409, "draft-conflict",
            "This draft was changed somewhere else. Read it again before you save."),
        DraftOutcome.FilesMissing => ApiProblems.Problem(409, "draft-files-missing",
            "The draft names a version or a file that isn't here. Send its files first."),
        DraftOutcome.TooLarge => ApiProblems.Problem(413, "upload-too-large",
            "A draft can have 2 MiB of text, and each of its files 32 MiB."),
        DraftOutcome.StorageFull => ApiProblems.Problem(402, "storage-quota-exceeded",
            "The workspace storage limit has been reached."),
        DraftOutcome.Unavailable => StudioProblems.For(StudioOutcome.UploadsUnavailable),
        _ => ApiProblems.NotFound()
    };
}
