using System.Text.Json.Serialization;
using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Application.Works;
using Ayrport.Format;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.RateLimits;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// Files that become versions (<see cref="UploadPackageCommand"/>, <see cref="MakeVersionCommand"/>) and how far their check is. The
/// rules are in the Application handlers, the bytes go to <see cref="IPackageUploadStorage"/>; this maps their outcomes.
/// </summary>
public static class UploadEndpoints
{
    internal sealed record CompleteBody(Guid[]? PartIds, string? Sha256);

    /// <param name="Revision">Of the draft that the person sees.</param>
    /// <param name="ReleaseRevision">Of its versions, as <c>X-Ayrport-Release-Revision</c> says it.</param>
    internal sealed record MakeVersionBody(Guid Revision,
        [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] long ReleaseRevision);

    /// <summary>One byte more than a file may have, so the answer to a larger one is ours.</summary>
    internal static readonly long MaxBody = new AyrLimits().File + 1;

    public static void MapUploadEndpoints(this WebApplication app)
    {
        // A build pipeline uploads with an API key, and follows the check, as well as a signed-in editor.
        var group = app.MapGroup("/api/workspaces/{workspaceId}").RequireAuthorization();
        group.MapPost("/uploads", Upload).AllowKeys(AgentScopes.Write).LimitUploads()
            .WithMetadata(new RequestSizeLimitAttribute(MaxBody));
        group.MapGet("/uploads/{uploadId:guid}", Status).AllowKeys(AgentScopes.Read);

        group.MapPost("/upload-parts", async (string workspaceId, HttpContext http, IMediator mediator, CancellationToken ct) =>
            StudioProblems.Answer(await mediator.Send(new StoreUploadPartCommand(http.User.Subject(), workspaceId,
                http.Request.ContentLength, http.Request.ContentType, http.Request.Body), ct)))
            .AllowKeys(AgentScopes.Write).Limit("upload-parts", 40).WithMetadata(new RequestSizeLimitAttribute(UploadParts.MaxBytes + 1));

        group.MapPost("/upload-parts/complete", async (string workspaceId, Guid? work, CompleteBody body, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
        {
            var upload = await mediator.Send(new UploadPackageCommand(http.User.Subject(), workspaceId, work, null, AyrFile.MediaType,
                Stream.Null, new UploadParts(body.PartIds, body.Sha256)), ct);
            return Answer(upload, http, $"/api/workspaces/{Uri.EscapeDataString(workspaceId)}/uploads");
        }).AllowKeys(AgentScopes.Write).LimitUploads().WithMetadata(new RequestSizeLimitAttribute(8192));

        // Only a person's own session writes projects.
        group.MapPost("/works/{workId:guid}/versions", async (string workspaceId, Guid workId, MakeVersionBody body, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
            http.User.AgentId() is not null || http.User.IsKey() ? ApiProblems.NotFound()
                : Answer(await mediator.Send(new MakeVersionCommand(http.User.Subject(), workspaceId, workId, body.Revision,
                    body.ReleaseRevision), ct), http, $"/api/workspaces/{Uri.EscapeDataString(workspaceId)}/uploads"))
            .LimitUploads().WithMetadata(new RequestSizeLimitAttribute(1024));
    }

    // The key or connection says which workspace.
    internal static void MapConnectorUploads(this WebApplication app)
    {
        var group = app.MapGroup("/mcp/uploads").ForAgents();
        group.MapPost("", async (Guid? work, HttpContext http, IMediator mediator, CancellationToken ct) =>
            AgentGrant.Of(http.User) is { CanWrite: true } grant ? await Upload(grant.WorkspaceId, work, http, mediator, ct)
                : throw new InsufficientScopeException(AgentScopes.Write))
            .LimitUploads().WithMetadata(new RequestSizeLimitAttribute(MaxBody));

        group.MapGet("/{uploadId:guid}", async (Guid uploadId, HttpContext http, IMediator mediator, CancellationToken ct) =>
            AgentGrant.Of(http.User) is { Editor: true } grant ? await Status(grant.WorkspaceId, uploadId, http, mediator, ct)
                : ApiProblems.NotFound()).LimitCatalog();
    }

    /// <param name="work">The title that the file has to be a version of. Without it the file's <c>id</c> says that.</param>
    private static async Task<IResult> Upload(string workspaceId, Guid? work, HttpContext http, IMediator mediator, CancellationToken ct) =>
        Answer(await mediator.Send(new UploadPackageCommand(http.User.Subject(), workspaceId, work, http.Request.ContentLength,
            http.Request.ContentType, http.Request.Body), ct), http, http.Request.Path.Value!.TrimEnd('/'));

    private static IResult Answer(StudioResult<UploadView> result, HttpContext http, string path)
    {
        if (result.Outcome == StudioOutcome.UploadsBusy) http.Response.Headers.RetryAfter = "10";
        return result.Outcome == StudioOutcome.Ok
            ? Results.Accepted($"{path}/{result.Value!.Id}", result.Value) : StudioProblems.For(result.Outcome);
    }

    private static async Task<IResult> Status(string workspaceId, Guid uploadId, HttpContext http, IMediator mediator,
        CancellationToken ct) =>
        await mediator.Send(new GetUploadQuery(http.User.Subject(), workspaceId, uploadId), ct) is { } upload
            ? Results.Ok(upload) : ApiProblems.NotFound();
}
