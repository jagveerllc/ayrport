using Jagveer.Platform.Runtime.RateLimits;
using System.Security.Claims;
using System.Text.Json;
using MediatR;
using Jagveer.Platform.Contracts.Problems;
using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Common;
using Ayrport.Application.Players;

namespace Ayrport.Api.Endpoints;

public sealed record DeleteMyDataBody(string? Confirm);

/// <summary>
/// The signed-in person's own data. Saves stay listable, readable, exportable and deletable after a
/// game is unpublished, hidden or retired, or its publisher loses publishing. Deleting their Ayrport data removes
/// their personal content. Their sign-in account stays.
/// </summary>
public static class PlayerDataEndpoints
{
    public static void MapPlayerDataEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/me/saves").RequireAuthorization().LimitPlayerData();
        group.MapGet("", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var saves = await mediator.Send(new ListMySavesQuery(http.User.Subject()), ct);
            if (saves is null) return ApiProblems.SignInRequired();
            return Results.Ok(saves);
        });

        // Every save, or one game's (?gameId=), as one JSON document: read and sent one save at a time, so an export
        // of any length holds one save (at most 1 MB) in memory.
        app.MapGet("/api/me/saves/export", async (Guid? gameId, HttpContext http, IMediator mediator,
            TimeProvider clock, ILoggerFactory loggers, CancellationToken ct) =>
        {
            var subject = http.User.Subject();
            if (subject is null) return ApiProblems.SignInRequired();
            await using var saves = (await mediator.Send(new ExportMySavesQuery(subject, gameId), ct))
                .GetAsyncEnumerator(ct);
            // Read the first one before the response starts, so a failure here still answers with a problem.
            var more = await saves.MoveNextAsync();
            http.Response.ContentType = "application/json; charset=utf-8";
            http.Response.Headers.ContentDisposition = gameId is { } id
                ? $"attachment; filename=ayrport-saves-{id:N}.json"
                : "attachment; filename=ayrport-saves.json";
            try
            {
                await using var writer = new Utf8JsonWriter(http.Response.Body);
                writer.WriteStartObject();
                writer.WriteString("exportedAt", clock.GetUtcNow());
                writer.WriteStartArray("saves");
                while (more)
                {
                    WriteSave(writer, saves.Current);
                    await writer.FlushAsync(ct);
                    more = await saves.MoveNextAsync();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
                await writer.FlushAsync(ct);
            }
            catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Part of the document has gone out: end the response, so the browser reports a failed download
                // rather than keeping half an export as if it were whole.
                loggers.CreateLogger(typeof(PlayerDataEndpoints)).LogWarning(error,
                    "A save export failed while it was sent");
                http.Abort();
            }
            return Results.Empty;
        }).RequireAuthorization().Limit("player-export", 6);

        // Every slot of every game, or of one game. Idempotent.
        group.MapDelete("", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var subject = http.User.Subject();
            if (subject is null) return ApiProblems.SignInRequired();
            await mediator.Send(new DeleteMySavesCommand(subject, null), ct);
            return Results.NoContent();
        });

        group.MapDelete("/{gameId:guid}", async (Guid gameId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var subject = http.User.Subject();
            if (subject is null) return ApiProblems.SignInRequired();
            await mediator.Send(new DeleteMySavesCommand(subject, gameId), ct);
            return Results.NoContent();
        });

        group.MapGet("/{gameId:guid}/{slot}", async (Guid gameId, string slot, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetMySaveQuery(http.User.Subject(), gameId, slot), ct);
            return result.Outcome == GameSaveOutcome.Ok
                ? GameSaveEndpoints.Save(http, result.Value!)
                : GameSaveEndpoints.Problem(result.Outcome);
        });

        group.MapDelete("/{gameId:guid}/{slot}", async (Guid gameId, string slot, HttpContext http,
            IMediator mediator, CancellationToken ct) => GameSaveEndpoints.Deleted(await mediator.Send(
                new DeleteMySaveCommand(http.User.Subject(), gameId, slot, http.Request.Headers.IfMatch.ToString()),
                ct)));

        app.MapPost("/api/me/data/delete", async (DeleteMyDataBody? body, HttpContext http, IMediator mediator,
                CancellationToken ct) =>
            {
                var deleted = await mediator.Send(new DeletePlayerDataCommand(http.User.Caller().Subject,
                    http.User.VerifiedEmail(), http.User.FindFirstValue("email"), body?.Confirm), ct);
                if (deleted is null)
                    return ApiProblems.Problem(400, "confirmation-mismatch",
                        "Type your email address exactly as it appears in your account to confirm.");
                return Results.Ok(new { deleted });
            })
            .RequireAuthorization()
            .LimitSensitive();
    }

    private static void WriteSave(Utf8JsonWriter writer, SaveExportItem row)
    {
        writer.WriteStartObject();
        writer.WriteString("gameId", row.GameId);
        writer.WriteString("gameTitle", row.GameTitle);
        writer.WriteString("slot", row.Slot);
        writer.WriteString("revision", SaveRevisions.Etag(row.Revision));
        writer.WriteString("updatedAt", row.UpdatedAt);
        writer.WritePropertyName("data");
        writer.WriteRawValue(row.DataJson, skipInputValidation: true);
        writer.WriteEndObject();
    }
}
