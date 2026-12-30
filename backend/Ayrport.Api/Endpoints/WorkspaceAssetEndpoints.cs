using System.Security.Cryptography;
using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Works;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

internal static class WorkspaceAssetEndpoints
{
    public static void Map(WebApplication app)
    {
        var assets = app.MapGroup("/api/workspaces/{workspaceId}/assets").RequireAuthorization();
        assets.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "private, no-store";
            if (http.User.AgentId() != null || http.User.IsKey()) return ApiProblems.NotFound();
            return await next(context);
        });
        assets.MapGet("", async (string workspaceId, HttpContext http, ISender sender, CancellationToken ct) =>
        {
            var versions = await sender.Send(new ListWorkspaceAssets(http.User.Subject(), workspaceId), ct);
            return versions == null ? ApiProblems.NotFound() : Results.Ok(versions);
        }).LimitEdits();

        assets.MapPost("", async (string workspaceId, AssetUpload upload, HttpContext http, ISender sender,
            CancellationToken ct) => Result(await sender.Send(new ReserveWorkspaceAsset(http.User.Subject(),
                workspaceId, upload), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(64 * 1024)).LimitDrafts();

        assets.MapPut("/{id:guid}", async (string workspaceId, Guid id, HttpContext http, ISender sender,
            CancellationToken ct) => Result(await sender.Send(new StoreWorkspaceAsset(http.User.Subject(),
                workspaceId, id, http.Request.ContentLength, http.Request.Body), ct)))
            .WithMetadata(new RequestSizeLimitAttribute(WorkDrafts.MaxFileBytes)).LimitDrafts();

        assets.MapGet("/{id:guid}", DownloadAsync).LimitMediaBytes();

        assets.MapDelete("/{assetId:guid}", async (string workspaceId, Guid assetId, Guid revision, HttpContext http,
            ISender sender, CancellationToken ct) =>
        {
            var result = await sender.Send(new DeleteWorkspaceAsset(http.User.Subject(), workspaceId, assetId, revision), ct);
            return result == AssetOutcome.Ok ? Results.NoContent() : Problem(result);
        }).LimitEdits();
    }

    private static async Task<IResult> DownloadAsync(string workspaceId, Guid id, HttpContext http, ISender sender,
        IDraftFiles files, CancellationToken ct)
    {
        var source = await sender.Send(new ReadWorkspaceAsset(http.User.Subject(), workspaceId, id), ct);
        if (source == null) return ApiProblems.NotFound();
        // Never hand a changed object to an editor, especially when the caller will render a vector or parse a project.
        var data = new byte[source.Bytes];
        using var buffer = new MemoryStream(data);
        try
        {
            await files.CopyAsync(source.BlobId, buffer, ct);
        }
        catch (Exception error) when (error is IOException or Google.GoogleApiException or NotSupportedException)
        {
            return Problem(AssetOutcome.Unavailable);
        }
        if (buffer.Position != source.Bytes || Convert.ToHexStringLower(SHA256.HashData(data)) != source.Sha256)
            return Problem(AssetOutcome.Unavailable);
        DraftEndpoints.DownloadHeaders(http.Response.Headers, "attachment");
        return Results.File(data, "application/octet-stream");
    }

    private static IResult Result<T>(AssetResult<T> result) =>
        result.Outcome == AssetOutcome.Ok ? Results.Ok(result.Value) : Problem(result.Outcome);

    private static IResult Problem(AssetOutcome outcome) => outcome switch
    {
        AssetOutcome.Invalid => ApiProblems.Invalid(
            "Check the asset name, rights, tags, file format, size, SHA-256 and source references."),
        AssetOutcome.TooLarge => ApiProblems.Problem(413, "upload-too-large",
            "Use up to 16 MiB for pictures, 512 KiB for SVG or 32 MiB for recordings and projects."),
        AssetOutcome.StorageFull => ApiProblems.Problem(402, "storage-quota-exceeded",
            "The workspace storage limit has been reached."),
        AssetOutcome.Full => ApiProblems.Problem(409, "asset-limit-reached",
            "This library holds up to 2,000 versions. Remove an unused asset before saving another."),
        AssetOutcome.Unavailable => ApiProblems.Problem(503, "asset-unavailable",
            "Private storage is unavailable. Try again later."),
        AssetOutcome.Conflict => ApiProblems.Problem(409, "asset-conflict",
            "The asset changed. Compare the latest version before trying again."),
        AssetOutcome.InUse => ApiProblems.Problem(409, "asset-in-use",
            "A title or saved version still uses this asset. Check where it is used before deleting it."),
        _ => ApiProblems.NotFound()
    };
}
