using Jagveer.Platform.Runtime.RateLimits;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Ayrport.Api.Auth;
using Ayrport.Api.Delivery;
using Ayrport.Api.Startup;
using Ayrport.Application.Common;
using Ayrport.Application.Players;

namespace Ayrport.Api.Endpoints;

public sealed record PutSaveBody([property: JsonConverter(typeof(GameJsonConverter))] JsonElement Data, string? RequestKey);

/// <summary>
/// Cloud saves for a game the player may play: list, read, write (with ETag preconditions and request keys) and
/// delete. The rules are in the Application handlers; this maps their outcomes and the ETag headers.
/// </summary>
public static class GameSaveEndpoints
{
    public static void MapGameSaveEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/games/{gameId:guid}/saves").RequireAuthorization().Limit("game-saves", 120);
        group.MapGet("", async (Guid gameId, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListGameSavesQuery(http.User.Subject(), gameId, Preview(http)), ct);
            return result.Outcome == GameSaveOutcome.Ok ? Results.Ok(result.Value) : Problem(result.Outcome);
        });

        group.MapGet("/{slot}", async (Guid gameId, string slot, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetGameSaveQuery(http.User.Subject(), gameId, Preview(http), slot),
                ct);
            return result.Outcome == GameSaveOutcome.Ok ? Save(http, result.Value!) : Problem(result.Outcome);
        });

        group.MapPut("/{slot}", async (Guid gameId, string slot, PutSaveBody? body, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
        {
            DeliveryHealth.Track(http, Preview(http) ? DeliveryAction.Preview : DeliveryAction.Save);
            var result = await mediator.Send(new PutGameSaveCommand(http.User.Subject(), gameId, Preview(http), slot,
                body is null || body.Data.ValueKind == JsonValueKind.Undefined ? null : body.Data.GetRawText(),
                body?.RequestKey, http.Request.Headers.IfMatch.ToString(),
                http.Request.Headers.IfNoneMatch.ToString()), ct);
            if (result.Outcome != GameSaveOutcome.Ok)
                return result.Outcome == GameSaveOutcome.PreconditionRequired
                    ? ApiProblems.Problem(428, "save-precondition-required",
                        "Set If-None-Match: * when creating a save.")
                    : Problem(result.Outcome);
            http.Response.Headers.ETag = result.Value!.Revision;
            return Results.Ok(result.Value);
        }).WithMetadata(new RequestSizeLimitAttribute(1_100_000));

        group.MapDelete("/{slot}", async (Guid gameId, string slot, HttpContext http, IMediator mediator,
            CancellationToken ct) => Deleted(await mediator.Send(new DeleteGameSaveCommand(http.User.Subject(),
                gameId, Preview(http), slot, http.Request.Headers.IfMatch.ToString()), ct)));
    }

    private static bool Preview(HttpContext http) => http.Request.Query["preview"] == "true";

    /// <summary>A slot with its revision as the ETag; never cached.</summary>
    internal static IResult Save(HttpContext http, SaveView save)
    {
        http.Response.Headers.ETag = save.Revision;
        return Results.Ok(save);
    }

    /// <summary>204, or why a slot wasn't deleted.</summary>
    internal static IResult Deleted(GameSaveOutcome outcome) => outcome switch
    {
        GameSaveOutcome.Ok => Results.NoContent(),
        GameSaveOutcome.PreconditionRequired =>
            ApiProblems.Problem(428, "save-precondition-required", "Set If-Match to delete a save."),
        _ => Problem(outcome)
    };

    internal static IResult Problem(GameSaveOutcome outcome) => outcome switch
    {
        GameSaveOutcome.SignInRequired => ApiProblems.SignInRequired(),
        GameSaveOutcome.SaveNotFound => ApiProblems.Problem(404, "save-not-found", "There is no save here."),
        GameSaveOutcome.RevisionChanged => ApiProblems.Problem(412, "save-conflict",
            "This save changed on another device."),
        GameSaveOutcome.KeyReused => ApiProblems.Problem(409, "request-key-reused",
            "This save request was already used for something else."),
        GameSaveOutcome.SlotLimit => ApiProblems.Problem(409, "save-limit",
            "Every save slot is in use. Delete a save first."),
        GameSaveOutcome.PlayerLimit => ApiProblems.Problem(409, "save-limit",
            "Your saves of all titles take up as much room as one person has. Delete some under My saves first."),
        GameSaveOutcome.WriteConflict => ApiProblems.Problem(409, "save-write-conflict",
            "This save changed at the same moment. Try again."),
        _ => ApiProblems.NotFound()
    };
}
