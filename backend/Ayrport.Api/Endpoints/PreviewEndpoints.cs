using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Previews;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

public static class PreviewEndpoints
{
    private const int MaxBody = 2048;
    public sealed record Publication(Guid StateToken, [property: System.Text.Json.Serialization.JsonRequired] Guid? RevisionId);

    public static void MapPreviewEndpoints(this WebApplication app)
    {
        app.MapGet("/api/explore", async (HttpContext http, int? limit, string? cursor, string? sort,
            bool? includeMature, bool? following, string? hide, ISender sender, CancellationToken ct) =>
        {
            var page = await sender.Send(new ExploreQuery(http.User.Subject(), limit ?? 8, cursor, null,
                sort ?? FeedSorts.Random, includeMature == true, following == true, hide?.Split(',')), ct);
            return page is null
                ? ApiProblems.Invalid("Use a limit from 1 to 20, a known sort and hide, and a valid cursor.")
                : Results.Ok(page);
        }).LimitCatalog();
        app.MapPut("/api/explore/seen/{cardId:guid}", async (HttpContext http, Guid cardId, ISender sender, CancellationToken ct) =>
        {
            if (http.User.Subject() is not { } subject) return Results.Unauthorized();
            await sender.Send(new MarkCardSeenCommand(subject, cardId), ct);
            return Results.NoContent();
        }).RequireAuthorization().LimitSeenCards();
        app.MapDelete("/api/explore/seen", async (HttpContext http, ISender sender, CancellationToken ct) =>
        {
            if (http.User.Subject() is not { } subject) return Results.Unauthorized();
            await sender.Send(new ForgetSeenCardsCommand(subject), ct);
            return Results.NoContent();
        }).RequireAuthorization().LimitPlayerData();
        app.MapGet("/api/explore/daily", async (HttpContext http, ISender sender, CancellationToken ct) =>
            Results.Ok(await sender.Send(new DailyChallengeQuery(http.User.Subject()), ct)))
            .LimitCatalog();

        const string route = "/works/{workId:guid}/previews";
        app.MapGet("/api" + route, async (HttpContext http, Guid workId, ISender sender, CancellationToken ct) =>
        {
            var page = await sender.Send(new ExploreQuery(http.User.Subject(), 20, null, workId), ct);
            return page is null ? ApiProblems.NotFound() : Results.Ok(page.Items);
        }).LimitCatalog();

        var studio = app.MapGroup("/api/workspaces/{workspaceId}" + route)
            .RequireAuthorization().LimitCatalog();
        studio.MapGet("", async (HttpContext http, string workspaceId, Guid workId, ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new StudioPreviews(http.User.Subject(), workspaceId, workId), ct);
            return result == null ? ApiProblems.NotFound() : Results.Ok(result);
        }).AllowKeys(AgentScopes.Read);

        studio.MapPost("", async (HttpContext http, string workspaceId, Guid workId,
            PreviewDraft body, ISender sender, CancellationToken ct) => Answer(await sender.Send(
                new ChangePreview(http.User.Subject(), workspaceId, workId, PreviewChange.Create, Draft: body), ct), 201))
            .WithMetadata(new RequestSizeLimitAttribute(MaxBody)).AllowKeys(AgentScopes.Write).LimitEdits();
        studio.MapPost("/{previewId:guid}/revisions", async (HttpContext http, string workspaceId, Guid workId,
            Guid previewId, PreviewDraft body, ISender sender, CancellationToken ct) => Answer(await sender.Send(
                new ChangePreview(http.User.Subject(), workspaceId, workId, PreviewChange.Revise, previewId, body,
                    body.StateToken), ct), 201))
            .WithMetadata(new RequestSizeLimitAttribute(MaxBody)).AllowKeys(AgentScopes.Write).LimitEdits();

        studio.MapPut("/{previewId:guid}/publication", async (HttpContext http, string workspaceId, Guid workId,
            Guid previewId, Publication body, ISender sender, CancellationToken ct) =>
        {
            if (http.DraftOnly()) return ApiProblems.PublishedWorkEditForbidden();
            return Answer(await sender.Send(new ChangePreview(http.User.Subject(), workspaceId, workId,
                PreviewChange.Publish, previewId, StateToken: body.StateToken, RevisionId: body.RevisionId), ct), 200);
        }).AllowKeys(AgentScopes.Write).LimitEdits();

        studio.MapDelete("/{previewId:guid}", async (HttpContext http, string workspaceId, Guid workId,
            Guid previewId, Guid stateToken, ISender sender, CancellationToken ct) => Answer(await sender.Send(
                new ChangePreview(http.User.Subject(), workspaceId, workId, PreviewChange.Retire, previewId,
                    StateToken: stateToken), ct), 204)).LimitEdits();
    }

    private static IResult Answer(PreviewAnswer answer, int status) => answer.Result switch
    {
        PreviewResult.Ok => status == 204 ? Results.NoContent() : Results.Json(answer.Item, statusCode: status),
        PreviewResult.Forbidden => StudioProblems.For(StudioOutcome.Forbidden),
        PreviewResult.Offline => StudioProblems.For(StudioOutcome.PublisherOffline),
        PreviewResult.Held => StudioProblems.For(StudioOutcome.Hidden),
        PreviewResult.Invalid => ApiProblems.Invalid("Choose a preview declared by the current release."),
        PreviewResult.Limit => ApiProblems.Problem(409, "preview-limit", "The release already has 20 previews."),
        PreviewResult.Conflict => ApiProblems.Problem(409, "preview-conflict",
            "Check the slug, parent publication and current preview state before retrying."),
        _ => ApiProblems.NotFound()
    };
}
