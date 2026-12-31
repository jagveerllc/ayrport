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

public sealed record PutSaveBody([property: JsonConverter(typeof(WorkJsonConverter))] JsonElement Data, string? RequestKey);

/// <summary>
/// Cloud saves for a work the player may play: list, read, write (with ETag preconditions and request keys) and
/// delete. The rules are in the Application handlers; this maps their outcomes and the ETag headers.
/// </summary>
public static class WorkSaveEndpoints
{
    public static void MapWorkSaveEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/works/{workId:guid}/saves").RequireAuthorization().Limit("work-saves", 120);
        group.MapGet("", async (Guid workId, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListWorkSavesQuery(http.User.Subject(), workId, Preview(http)), ct);
            return result.Outcome == WorkSaveOutcome.Ok ? Results.Ok(result.Value) : Problem(result.Outcome);
        });

        group.MapGet("/{slot}", async (Guid workId, string slot, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetWorkSaveQuery(http.User.Subject(), workId, Preview(http), slot),
                ct);
            return result.Outcome == WorkSaveOutcome.Ok ? Save(http, result.Value!) : Problem(result.Outcome);
        });

        group.MapPut("/{slot}", async (Guid workId, string slot, PutSaveBody? body, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
        {
            DeliveryHealth.Track(http, Preview(http) ? DeliveryAction.OwnerPreview : DeliveryAction.Save);
            var result = await mediator.Send(new PutWorkSaveCommand(http.User.Subject(), workId, Preview(http), slot,
                body is null || body.Data.ValueKind == JsonValueKind.Undefined ? null : body.Data.GetRawText(),
                body?.RequestKey, http.Request.Headers.IfMatch.ToString(),
                http.Request.Headers.IfNoneMatch.ToString()), ct);
            if (result.Outcome != WorkSaveOutcome.Ok)
                return result.Outcome == WorkSaveOutcome.PreconditionRequired
                    ? ApiProblems.Problem(428, "save-precondition-required",
                        "Set If-None-Match: * when creating a save.")
                    : Problem(result.Outcome);
            http.Response.Headers.ETag = result.Value!.Revision;
            return Results.Ok(result.Value);
        }).WithMetadata(new RequestSizeLimitAttribute(1_100_000));

        group.MapDelete("/{slot}", async (Guid workId, string slot, HttpContext http, IMediator mediator,
            CancellationToken ct) => Deleted(await mediator.Send(new DeleteWorkSaveCommand(http.User.Subject(),
                workId, Preview(http), slot, http.Request.Headers.IfMatch.ToString()), ct)));
    }

    private static bool Preview(HttpContext http) => http.Request.Query["preview"] == "true";

    /// <summary>A slot with its revision as the ETag; never cached.</summary>
    internal static IResult Save(HttpContext http, SaveView save)
    {
        http.Response.Headers.ETag = save.Revision;
        return Results.Ok(save);
    }

    /// <summary>204, or why a slot wasn't deleted.</summary>
    internal static IResult Deleted(WorkSaveOutcome outcome) => outcome switch
    {
        WorkSaveOutcome.Ok => Results.NoContent(),
        WorkSaveOutcome.PreconditionRequired =>
            ApiProblems.Problem(428, "save-precondition-required", "Set If-Match to delete a save."),
        _ => Problem(outcome)
    };

    internal static IResult Problem(WorkSaveOutcome outcome) => outcome switch
    {
        WorkSaveOutcome.SignInRequired => ApiProblems.SignInRequired(),
        WorkSaveOutcome.SaveNotFound => ApiProblems.Problem(404, "save-not-found", "There is no save here."),
        WorkSaveOutcome.RevisionChanged => ApiProblems.Problem(412, "save-conflict",
            "This save changed on another device."),
        WorkSaveOutcome.KeyReused => ApiProblems.Problem(409, "request-key-reused",
            "This save request was already used for something else."),
        WorkSaveOutcome.SlotLimit => ApiProblems.Problem(409, "save-limit",
            "Every save slot is in use. Delete a save first."),
        WorkSaveOutcome.PlayerLimit => ApiProblems.Problem(409, "save-limit",
            "Your saves of all titles take up as much room as one person has. Delete some under My saves first."),
        WorkSaveOutcome.WriteConflict => ApiProblems.Problem(409, "save-write-conflict",
            "This save changed at the same moment. Try again."),
        _ => ApiProblems.NotFound()
    };
}
