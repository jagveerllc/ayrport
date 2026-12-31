using System.Globalization;
using System.Text.Json;
using Ayrport.Api.Auth;
using Ayrport.Api.Delivery;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

/// <summary><c>PUT /api/workspaces/{workspaceId}/works/{workId}/draft</c>'s body.</summary>
public sealed record SaveDraftBody(JsonElement Content, Guid? ReleaseId, Guid? Revision, IReadOnlyList<string>? Files);

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/works/{workId}/draft/assistant</c>'s body. <paramref name="Model"/> is one of
/// <c>settings.ai.models</c> of <c>/api/config</c>, or null for the default.
/// </summary>
public sealed record AssistantBody(Guid Revision, string ReleaseRevision, string Brief, IReadOnlyList<AssistantSelection> Files,
    string? Model = null);

public sealed record AssistantOffer(bool Enabled, int MaximumFiles, int MaximumCharacters);

/// <summary><c>POST /api/workspaces/{workspaceId}/works/{workId}/draft/files</c>'s body.</summary>
public sealed record TakeDraftFilesBody(IReadOnlyList<string> Files);

/// <summary>The files that still have to be sent.</summary>
public sealed record MissingDraftFiles(IReadOnlyList<string> Missing);

/// <summary>What people are writing in the Studio and no version has yet. Keys and assistants save versions.</summary>
public static class DraftEndpoints
{
    private const string RevisionHeader = "If-Ayrport-Release-Revision";
    private const string InvalidRevision = $"Send one non-negative integer in {RevisionHeader}.";

    public static void Map(WebApplication app)
    {
        var draft = app.MapGroup("/api/workspaces/{workspaceId}/works/{workId:guid}/draft").RequireAuthorization();
        draft.MapGet("/assistant", async (string workspaceId, Guid workId, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return await mediator.Send(new OffersAssistantQuery(http.User.Subject(), workspaceId, workId), ct) is { } enabled
                ? Results.Ok(new AssistantOffer(enabled, DraftAssistant.MaxFiles, DraftAssistant.MaxCharacters))
                : ApiProblems.NotFound();
        }).LimitEdits();
        draft.MapPost("/assistant", async (string workspaceId, Guid workId, AssistantBody body, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var result = await mediator.Send(new SuggestDraftEditsCommand(http.User.Subject(), workspaceId, workId, body.Revision,
                body.ReleaseRevision, body.Brief, body.Files, body.Model), ct);
            return result.Outcome switch
            {
                DraftOutcome.Ok => Results.Ok(result.Value),
                DraftOutcome.Invalid => ApiProblems.Invalid($"Select up to {DraftAssistant.MaxCharacters:N0} characters of saved " +
                    "files, without keys or passwords."),
                _ => Problem(result.Outcome)
            };
        }).WithMetadata(new RequestSizeLimitAttribute(24 * 1024)).LimitAiRequests();
        draft.MapGet("", async (string workspaceId, Guid workId, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetDraftQuery(http.User.Subject(), workspaceId, workId), ct);
            if (result is null) return ApiProblems.NotFound();
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers["X-Ayrport-Release-Revision"] = result.ReleaseRevision.ToString(CultureInfo.InvariantCulture);
            return result.Draft is { } found ? Results.Ok(found) : Results.NoContent();
        }).LimitEdits();
        draft.MapPut("", async (string workspaceId, Guid workId, SaveDraftBody body, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            if (!ReadReleaseRevision(http, out var expected)) return ApiProblems.Invalid(InvalidRevision);
            var result = await mediator.Send(new SaveDraftCommand(http.User.Subject(), workspaceId, workId, body.Content,
                body.ReleaseId, body.Revision, body.Files, expected), ct);
            return result.Outcome == DraftOutcome.Ok ? Results.Ok(result.Value) : Problem(result.Outcome);
        }).WithMetadata(new RequestSizeLimitAttribute(WorkDrafts.MaxBytes + 128 * 1024)).LimitDrafts();
        draft.MapDelete("", async (string workspaceId, Guid workId, Guid? revision, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            if (!ReadReleaseRevision(http, out var expected)) return ApiProblems.Invalid(InvalidRevision);
            var outcome = await mediator.Send(new DeleteDraftCommand(http.User.Subject(), workspaceId, workId, revision,
                expected), ct);
            return outcome == DraftOutcome.Ok ? Results.NoContent() : Problem(outcome);
        }).LimitDrafts();
        draft.MapPost("/files", async (string workspaceId, Guid workId, TakeDraftFilesBody body, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new TakeDraftFilesCommand(http.User.Subject(), workspaceId, workId, body.Files), ct);
            return result.Outcome == DraftOutcome.Ok ? Results.Ok(new MissingDraftFiles(result.Value!)) : Problem(result.Outcome);
        }).LimitDrafts();
        draft.MapPut("/files/{sha256}", async (string workspaceId, Guid workId, string sha256, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
        {
            var outcome = await mediator.Send(new SaveDraftFileCommand(http.User.Subject(), workspaceId, workId, sha256,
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

    internal static bool ReadReleaseRevision(HttpContext http, out long? expected)
    {
        expected = null;
        if (!http.Request.Headers.TryGetValue(RevisionHeader, out var values)) return true;
        if (values.Count != 1 || !long.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            return false;
        expected = value;
        return true;
    }

    private static async Task<IResult> ReadFileAsync(string workspaceId, Guid workId, string sha256, HttpContext http,
        IMediator mediator, IDraftFiles files, WorkDeliverySettings delivery, SharedLibraryStore libraries, CancellationToken ct)
    {
        if (await mediator.Send(new ReadDraftFileQuery(http.User.Subject(), workspaceId, workId, sha256), ct) is not { } file)
            return ApiProblems.NotFound();
        // It is what somebody uploaded, so it is a download and never a page or a picture of this origin.
        DownloadHeaders(http.Response.Headers, "attachment");
        http.Response.ContentType = "application/octet-stream";
        if (delivery.SharedLibraries.ContainsKey(sha256) &&
            await libraries.OpenAsync(sha256, ReleaseFiles.AcceptsBrotli(http.Request), ct) is ({ } library, var encoded))
        {
            // Everybody can have this one. So it comes compressed, and stays in the browser for the next look at the draft.
            http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            http.Response.Headers.Vary = "Accept-Encoding";
            if (encoded) http.Response.Headers.ContentEncoding = ReleaseEncodings.Brotli;
            http.Response.ContentLength = library.Length;
            await using (library) await library.CopyToAsync(http.Response.Body, ct);
            return Results.Empty;
        }
        http.Response.ContentLength = file.Bytes;
        await files.CopyAsync(file.Id, http.Response.Body, ct);
        return Results.Empty;
    }

    internal static void DownloadHeaders(IHeaderDictionary headers, string disposition)
    {
        headers.CacheControl = "private, no-store";
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers.ContentDisposition = disposition;
    }

    private static IResult Problem(DraftOutcome outcome) => outcome switch
    {
        DraftOutcome.Invalid => ApiProblems.Invalid("A project is a list of files, each with a path and its text or SHA-256. Send it with the current release revision."),
        DraftOutcome.Conflict => ApiProblems.Problem(409, "draft-conflict",
            "The draft or its versions changed. Compare them before saving again."),
        DraftOutcome.FilesMissing => ApiProblems.Problem(409, "draft-files-missing",
            "The draft names a version or a file that isn't here. Send its files first."),
        DraftOutcome.TooLarge => ApiProblems.Problem(413, "upload-too-large",
            "A draft can have 2 MiB of text, and each of its files 64 MiB."),
        DraftOutcome.StorageFull => ApiProblems.Problem(402, "storage-quota-exceeded",
            "The workspace storage limit has been reached."),
        DraftOutcome.Unavailable => StudioProblems.For(StudioOutcome.UploadsUnavailable),
        _ => ApiProblems.NotFound()
    };
}
