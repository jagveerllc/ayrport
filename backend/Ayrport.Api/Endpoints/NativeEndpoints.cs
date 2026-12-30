using Jagveer.Platform.Runtime.SignIn;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Application.Workspaces;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// Poems, graphics and tracks. They share the draft, active release, publication and audience routes of games;
/// their content is validated data, never a web package.
/// </summary>
public static class NativeEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapPost("/api/workspaces/{workspaceId}/games/{gameId:guid}/editions", CreateAsync)
            .RequireAuthorization().AllowKeys(AgentScopes.Write).LimitMediaUploads()
            .WithMetadata(new RequestSizeLimitAttribute(512 * 1024));
        app.MapGet("/api/workspaces/{workspaceId}/games/{gameId:guid}/editions/{releaseId:guid}/export", ExportAsync)
            .RequireAuthorization().LimitPackageDownloads();
        app.MapGet("/api/works/{gameId:guid}", GetAsync).LimitCatalog();
        app.MapMethods("/api/works/{gameId:guid}/images/{mediaId:guid}/{rendition}",
            [HttpMethods.Get, HttpMethods.Head], ImageAsync).LimitMediaBytes();
    }

    /// <summary>What a request for a work asks for; its answers are never kept by a cache.</summary>
    internal static WorkRequest Request(HttpContext http, Guid gameId)
    {
        return new WorkRequest(http.User.Subject(), gameId,
            http.Request.Query["preview"] == "true",
            http.Request.Query.TryGetValue("releaseId", out var releaseId) ? releaseId.ToString() : null);
    }

    internal static IResult Refused(WorkReadOutcome outcome, HttpContext http) => outcome switch
    {
        WorkReadOutcome.DownloadLimit => ApiProblems.DownloadLimitReached(),
        WorkReadOutcome.VisitorDownloadLimit => ApiProblems.VisitorDownloadLimitReached(http.User.Subject()),
        WorkReadOutcome.TitleOffline => ApiProblems.Unavailable(AccessDecision.TitleOffline),
        _ => ApiProblems.NotFound()
    };

    private static async Task<IResult> CreateAsync(string workspaceId, Guid gameId, EditionInput input,
        HttpContext http, IMediator mediator, CancellationToken ct)
    {
        if (!DraftEndpoints.ReadReleaseRevision(http, out var changes))
            return ApiProblems.Invalid("Check the current release revision.");
        Guid? expected = null;
        if (http.Request.Headers.TryGetValue("If-Ayrport-Draft-Revision", out var header))
        {
            if (!Guid.TryParseExact(header, "D", out var draft) || changes is null)
                return ApiProblems.Invalid("Check the current draft and release revisions.");
            expected = draft;
        }
        var result = await mediator.Send(new CreateEditionCommand(http.User.Subject(), workspaceId, gameId, input,
            http.DraftOnly()) { ExpectedDraft = expected, ExpectedReleases = changes }, ct);
        return result.Outcome == EditionOutcome.Ok
            ? Results.Created($"/api/works/{gameId}?preview=true&releaseId={result.ReleaseId}", new { result.ReleaseId })
            : Problem(result);
    }

    internal static IResult Problem(EditionResult result) => result.Outcome switch
    {
        EditionOutcome.PublisherOffline => StudioProblems.For(StudioOutcome.PublisherOffline),
        EditionOutcome.Hidden => StudioProblems.For(StudioOutcome.Hidden),
        EditionOutcome.PublishedGameEditForbidden => ApiProblems.PublishedGameEditForbidden(),
        EditionOutcome.DraftConflict => ApiProblems.Problem(409, "draft-conflict",
            "The draft or a version changed. Compare changes before saving again."),
        EditionOutcome.Conflict => ApiProblems.Problem(409, "game-conflict",
            "This title changed in another session. Reload the page and try again."),
        EditionOutcome.Invalid => ApiProblems.Invalid(result.Message!),
        EditionOutcome.TooLarge => ApiProblems.Problem(413, "upload-too-large", "Edition exceeds your upload limit."),
        EditionOutcome.StorageFull => ApiProblems.Problem(402, "storage-quota-exceeded",
            "The workspace storage limit has been reached."),
        _ => ApiProblems.NotFound()
    };

    private static async Task<IResult> ExportAsync(string workspaceId, Guid gameId, Guid releaseId, HttpContext http,
        IMediator mediator, CancellationToken ct)
    {
        if (await mediator.Send(new ExportEditionQuery(http.User.Subject(), workspaceId, gameId, releaseId), ct)
            is not { } export) return ApiProblems.NotFound();
        var headers = http.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        return Results.File(JsonSerializer.SerializeToUtf8Bytes(export, JsonSerializerOptions.Web),
            "application/json", $"edition-{releaseId:N}.json");
    }

    private static async Task<IResult> GetAsync(Guid gameId, HttpContext http, IMediator mediator, CancellationToken ct)
    {
        var read = await mediator.Send(new GetWorkQuery(Request(http, gameId)), ct);
        if (read.Value is not { } page) return Refused(read.Outcome, http);
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.Bytes(page, "application/json; charset=utf-8");
    }

    private static async Task<IResult> ImageAsync(Guid gameId, Guid mediaId, string rendition, HttpContext http,
        IMediator mediator, IGameMediaStorage storage, CancellationToken ct)
    {
        var read = await mediator.Send(new ReadWorkImageQuery(Request(http, gameId), mediaId, rendition,
            http.Request.Query["download"] == "true", Metered: !HttpMethods.IsHead(http.Request.Method)), ct);
        if (read.Value is not { } image) return Refused(read.Outcome, http);
        if (image.DownloadName is { } name)
            http.Response.Headers.ContentDisposition = $"attachment; filename=\"{name}\"";
        return await GameMediaEndpoints.ServeAsync(http, storage, MediaResult<MediaReadGrant>.Ok(image.Grant), ct);
    }
}
