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
                ? ApiProblems.Invalid("Use a limit from 1 to 20, kinds such as game,story, a known sort and hide, and a valid cursor.")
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

        // What the feed shows of one poem, graphic or track, for the address that comes back to its card.
        MapCards(app, "/api/works/{gameId:guid}/cards", "poem", "image", "track");
        MapSamples(app, "/games/{gameId:guid}/gamelets", false);
        MapSamples(app, "/stories/{gameId:guid}/excerpts", true);
    }

    private static void MapCards(WebApplication app, string route, params string[] kinds) =>
        app.MapGet(route, async (HttpContext http, Guid gameId, ISender sender, CancellationToken ct) =>
        {
            var page = await sender.Send(new ExploreQuery(http.User.Subject(), 20, null, kinds, gameId), ct);
            return page is null ? ApiProblems.NotFound() : Results.Ok(page.Items);
        }).LimitCatalog();

    private static void MapSamples(WebApplication app, string route, bool story)
    {
        MapCards(app, "/api" + route, story ? "story" : "game");

        var studio = app.MapGroup("/api/workspaces/{workspaceId}" + route)
            .RequireAuthorization().LimitCatalog();
        studio.MapGet("", async (HttpContext http, string workspaceId, Guid gameId, ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new StudioGamelets(http.User.Subject(), workspaceId, gameId, story), ct);
            return result == null ? ApiProblems.NotFound() : Results.Ok(result);
        }).AllowKeys(AgentScopes.Read);

        studio.MapPost("", async (HttpContext http, string workspaceId, Guid gameId,
            GameletDraft body, ISender sender, CancellationToken ct) => Answer(await sender.Send(
                new ChangeGamelet(http.User.Subject(), workspaceId, gameId, GameletChange.Create, Draft: body, Story: story), ct), 201, story))
            .WithMetadata(new RequestSizeLimitAttribute(MaxBody)).AllowKeys(AgentScopes.Write).LimitEdits();
        studio.MapPost("/{gameletId:guid}/revisions", async (HttpContext http, string workspaceId, Guid gameId,
            Guid gameletId, GameletDraft body, ISender sender, CancellationToken ct) => Answer(await sender.Send(
                new ChangeGamelet(http.User.Subject(), workspaceId, gameId, GameletChange.Revise, gameletId, body,
                    body.StateToken, Story: story), ct), 201, story))
            .WithMetadata(new RequestSizeLimitAttribute(MaxBody)).AllowKeys(AgentScopes.Write).LimitEdits();

        studio.MapPut("/{gameletId:guid}/publication", async (HttpContext http, string workspaceId, Guid gameId,
            Guid gameletId, Publication body, ISender sender, CancellationToken ct) =>
        {
            if (http.DraftOnly()) return ApiProblems.PublishedGameEditForbidden();
            return Answer(await sender.Send(new ChangeGamelet(http.User.Subject(), workspaceId, gameId,
                GameletChange.Publish, gameletId, StateToken: body.StateToken, RevisionId: body.RevisionId, Story: story), ct), 200, story);
        }).AllowKeys(AgentScopes.Write).LimitEdits();

        studio.MapDelete("/{gameletId:guid}", async (HttpContext http, string workspaceId, Guid gameId,
            Guid gameletId, Guid stateToken, ISender sender, CancellationToken ct) => Answer(await sender.Send(
                new ChangeGamelet(http.User.Subject(), workspaceId, gameId, GameletChange.Retire, gameletId,
                    StateToken: stateToken, Story: story), ct), 204, story)).LimitEdits();
    }

    private static IResult Answer(GameletAnswer answer, int status, bool story) => answer.Result switch
    {
        GameletResult.Ok => status == 204 ? Results.NoContent() : Results.Json(answer.Item, statusCode: status),
        GameletResult.Forbidden => StudioProblems.For(StudioOutcome.Forbidden),
        GameletResult.Offline => StudioProblems.For(StudioOutcome.PublisherOffline),
        GameletResult.Held => StudioProblems.For(StudioOutcome.Hidden),
        GameletResult.Invalid when story => ApiProblems.Invalid("Choose an excerpt that the current version declares."),
        GameletResult.Limit when story => ApiProblems.Problem(409, "excerpt-limit",
            "The story already has 20 excerpts."),
        GameletResult.Conflict when story => ApiProblems.Problem(409, "excerpt-conflict",
            "Check the current version, audience, advisories and revision before retrying."),
        GameletResult.Invalid => ApiProblems.Invalid("Choose a gamelet that the current version declares, with a valid optional achievement."),
        GameletResult.Limit => ApiProblems.Problem(409, "gamelet-limit", "The game already has 20 gamelets."),
        GameletResult.Conflict => ApiProblems.Problem(409, "gamelet-conflict",
            "Check the slug, parent publication and current gamelet state before retrying."),
        _ => ApiProblems.NotFound()
    };
}
