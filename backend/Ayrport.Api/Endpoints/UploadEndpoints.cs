using System.Globalization;
using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Application.Works;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.RateLimits;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// Package uploads (<see cref="UploadPackageCommand"/>, with an optional <c>?version=</c> label for the release) and
/// their processing state. The rules are in the Application handlers, the bytes go to
/// <see cref="IPackageUploadStorage"/>; this maps their outcomes.
/// </summary>
public static class UploadEndpoints
{
    internal sealed record CompleteBody(Guid[]? PartIds, string? Sha256, string? Version);

    public static void MapUploadEndpoints(this WebApplication app)
    {
        // A build pipeline uploads with an API key, and follows the processing, as well as a signed-in editor.
        var group = app.MapGroup("/api/workspaces/{workspaceId}/games/{gameId:guid}/uploads")
            .RequireAuthorization();
        group.MapPost("", Upload).AllowKeys(AgentScopes.Write).LimitUploads()
            .WithMetadata(new RequestSizeLimitAttribute(GamePackageInspector.MaxArchiveBytes + 1));
        group.MapGet("/{uploadId:guid}", Status).AllowKeys(AgentScopes.Read);

        var parts = app.MapGroup("/api/workspaces/{workspaceId}/games/{gameId:guid}/upload-parts")
            .RequireAuthorization().AllowKeys(AgentScopes.Write);
        parts.MapPost("", async (string workspaceId, Guid gameId, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var part = await mediator.Send(new StoreUploadPartCommand(http.User.Subject(), workspaceId, gameId,
                http.Request.ContentLength, http.Request.ContentType, http.Request.Body), ct);
            return part.Outcome == StudioOutcome.Ok ? Results.Ok(part.Value) : StudioProblems.For(part.Outcome);
        }).Limit("upload-parts", 20).WithMetadata(new RequestSizeLimitAttribute(UploadParts.MaxBytes + 1));

        parts.MapPost("/complete", async (string workspaceId, Guid gameId, CompleteBody body,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            if (SchemaProblem(http) is { } problem) return problem;
            var upload = await mediator.Send(new UploadPackageCommand(http.User.Subject(), workspaceId, gameId,
                null, "application/zip", Stream.Null, body.Version, new UploadParts(body.PartIds, body.Sha256),
                ReleaseSchema: GamePackageManifest.ArtifactSchemaVersion), ct);
            if (upload.Outcome == StudioOutcome.UploadsBusy)
                http.Response.Headers.RetryAfter = "10";
            return Answer(upload, $"/api/workspaces/{Uri.EscapeDataString(workspaceId)}/games/{gameId}/uploads");
        }).LimitUploads().WithMetadata(new RequestSizeLimitAttribute(8192));
    }

    // The key or connection says which workspace.
    internal static void MapConnectorUploads(this WebApplication app)
    {
        var group = app.MapGroup("/mcp/games/{gameId:guid}/uploads").ForAgents();
        group.MapPost("", async (Guid gameId, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            if (AgentGrant.Of(http.User) is not { CanWrite: true } grant) throw new InsufficientScopeException(AgentScopes.Write);
            return await Upload(grant.WorkspaceId, gameId, http, mediator, ct);
        }).LimitUploads().WithMetadata(new RequestSizeLimitAttribute(GamePackageInspector.MaxArchiveBytes + 1));

        group.MapGet("/{uploadId:guid}", async (Guid gameId, Guid uploadId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            if (AgentGrant.Of(http.User) is not { Editor: true } grant) return ApiProblems.NotFound();
            return await Status(grant.WorkspaceId, gameId, uploadId, http, mediator, ct);
        }).LimitCatalog();
    }

    /// <summary>The uploader says which release format it made, so an old one learns that it is old.</summary>
    private static IResult? SchemaProblem(HttpContext http)
    {
        const string header = "Ayrport-Release-Schema";
        var schema = GamePackageManifest.ArtifactSchemaVersion.ToString(CultureInfo.InvariantCulture);
        return http.Request.Headers[header] == schema ? null : ApiProblems.Invalid(
            $"Send the header {header}: {schema} with the upload. An upload script that doesn't is from another version of " +
            "Ayrport: download it again from this site.");
    }

    private static async Task<IResult> Upload(string workspaceId, Guid gameId, HttpContext http, IMediator mediator,
        CancellationToken ct)
    {
        if (SchemaProblem(http) is { } problem) return problem;
        ProjectRevision? project = null;
        var hasBuild = http.Request.Headers.TryGetValue("If-Ayrport-Build", out var build);
        if (hasBuild || http.Request.Headers.ContainsKey("Ayrport-Project-Mode") ||
            http.Request.Headers.ContainsKey("If-Ayrport-Release-Revision") ||
            http.Request.Headers.ContainsKey("If-Ayrport-Draft-Revision"))
        {
            if (http.User.AgentId() != null || http.User.IsKey()) return ApiProblems.NotFound();
            if (!DraftEndpoints.ReadReleaseRevision(http, out var releases) || releases == null ||
                !Guid.TryParseExact(http.Request.Headers["If-Ayrport-Draft-Revision"], "D", out var draft))
                return ApiProblems.Invalid("Send the current draft and release revisions together.");
            var mode = http.Request.Headers.TryGetValue("Ayrport-Project-Mode", out var values) ? values.ToString() : "full";
            if (mode != "full" || !hasBuild) return ApiProblems.Invalid("Test the current project before saving a version.");
            if (!Guid.TryParseExact(build, "D", out var id))
                return ApiProblems.Invalid("Send the build you tested.");
            project = new ProjectRevision(draft, releases.Value, mode, id);
        }
        var result = await mediator.Send(new UploadPackageCommand(http.User.Subject(), workspaceId, gameId,
            http.Request.ContentLength, http.Request.ContentType, http.Request.Body,
            http.Request.Query["version"].LastOrDefault(), Project: project, ReleaseSchema: GamePackageManifest.ArtifactSchemaVersion), ct);
        return Answer(result, http.Request.Path.Value!.TrimEnd('/'));
    }

    private static IResult Answer(StudioResult<UploadView> result, string path) =>
        result.Outcome == StudioOutcome.Ok
            ? Results.Accepted($"{path}/{result.Value!.Id}", result.Value)
            : StudioProblems.For(result.Outcome);

    private static async Task<IResult> Status(string workspaceId, Guid gameId, Guid uploadId, HttpContext http,
        IMediator mediator, CancellationToken ct)
    {
        var upload = await mediator.Send(new GetUploadQuery(http.User.Subject(), workspaceId, gameId, uploadId),
            ct);
        return upload is null ? ApiProblems.NotFound() : Results.Ok(upload);
    }
}
