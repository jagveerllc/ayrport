using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Gamelets;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

public static class GameletEndpoints
{
    private const int MaxBody = 2048;
    public sealed record Publication(Guid StateToken, [property: System.Text.Json.Serialization.JsonRequired] Guid? RevisionId);

    public static void MapGameletEndpoints(this WebApplication app)
    {
        app.MapGet("/api/explore", async (HttpContext http, int? limit, string? cursor, string? kinds, string? sort,
            bool? includeMature, bool? following, string? hide, ISender sender, CancellationToken ct) =>
        {
            var page = await sender.Send(new ExploreQuery(http.User.Subject(), limit ?? 8, cursor, kinds?.Split(','), null,
                sort ?? FeedSorts.Random, includeMature == true, following == true, hide?.Split(',')), ct);
            return page is null
                ? ApiProblems.Invalid("Use a limit from 1 to 20, game as the optional kind, a known sort and hide, and a valid cursor.")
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

        const string route = "/games/{gameId:guid}/gamelets";
        app.MapGet("/api" + route, async (HttpContext http, Guid gameId, ISender sender, CancellationToken ct) =>
        {
            var page = await sender.Send(new ExploreQuery(http.User.Subject(), 20, null, [PublicationKinds.Game], gameId), ct);
            return page is null ? ApiProblems.NotFound() : Results.Ok(page.Items);
        }).LimitCatalog();

        var studio = app.MapGroup("/api/workspaces/{workspaceId}" + route)
            .RequireAuthorization().LimitCatalog();
        studio.MapGet("", async (HttpContext http, string workspaceId, Guid gameId, ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new StudioGamelets(http.User.Subject(), workspaceId, gameId), ct);
            return result == null ? ApiProblems.NotFound() : Results.Ok(result);
        }).AllowKeys(AgentScopes.Read);

        studio.MapPost("", async (HttpContext http, string workspaceId, Guid gameId,
            GameletDraft body, ISender sender, CancellationToken ct) => Answer(await sender.Send(
                new ChangeGamelet(http.User.Subject(), workspaceId, gameId, GameletChange.Create, Draft: body), ct), 201))
            .WithMetadata(new RequestSizeLimitAttribute(MaxBody)).AllowKeys(AgentScopes.Write).LimitEdits();
        studio.MapPost("/{gameletId:guid}/revisions", async (HttpContext http, string workspaceId, Guid gameId,
            Guid gameletId, GameletDraft body, ISender sender, CancellationToken ct) => Answer(await sender.Send(
                new ChangeGamelet(http.User.Subject(), workspaceId, gameId, GameletChange.Revise, gameletId, body,
                    body.StateToken), ct), 201))
            .WithMetadata(new RequestSizeLimitAttribute(MaxBody)).AllowKeys(AgentScopes.Write).LimitEdits();

        studio.MapPut("/{gameletId:guid}/publication", async (HttpContext http, string workspaceId, Guid gameId,
            Guid gameletId, Publication body, ISender sender, CancellationToken ct) =>
        {
            if (http.DraftOnly()) return ApiProblems.PublishedGameEditForbidden();
            return Answer(await sender.Send(new ChangeGamelet(http.User.Subject(), workspaceId, gameId,
                GameletChange.Publish, gameletId, StateToken: body.StateToken, RevisionId: body.RevisionId), ct), 200);
        }).AllowKeys(AgentScopes.Write).LimitEdits();

        studio.MapDelete("/{gameletId:guid}", async (HttpContext http, string workspaceId, Guid gameId,
            Guid gameletId, Guid stateToken, ISender sender, CancellationToken ct) => Answer(await sender.Send(
                new ChangeGamelet(http.User.Subject(), workspaceId, gameId, GameletChange.Retire, gameletId,
                    StateToken: stateToken), ct), 204)).LimitEdits();
    }

    private static IResult Answer(GameletAnswer answer, int status) => answer.Result switch
    {
        GameletResult.Ok => status == 204 ? Results.NoContent() : Results.Json(answer.Item, statusCode: status),
        GameletResult.Forbidden => StudioProblems.For(StudioOutcome.Forbidden),
        GameletResult.Offline => StudioProblems.For(StudioOutcome.PublisherOffline),
        GameletResult.Held => StudioProblems.For(StudioOutcome.Hidden),
        GameletResult.Invalid => ApiProblems.Invalid("Choose a preview declared by the current release."),
        GameletResult.Limit => ApiProblems.Problem(409, "gamelet-limit", "The release already has 20 previews."),
        GameletResult.Conflict => ApiProblems.Problem(409, "gamelet-conflict",
            "Check the slug, parent publication and current preview state before retrying."),
        _ => ApiProblems.NotFound()
    };
}
