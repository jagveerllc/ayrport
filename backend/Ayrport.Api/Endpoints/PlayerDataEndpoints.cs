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
/// work is unpublished, hidden or retired, or its publisher loses publishing. Deleting their Ayrport data removes
/// their personal content. Their sign-in account stays.
/// </summary>
public static class PlayerDataEndpoints
{
    public static void MapPlayerDataEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/me/saves").RequireAuthorization().LimitPlayerData();
        group.MapGet("", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
            http.User.Subject() is { } subject ? Results.Ok(await mediator.Send(new ListMySavesQuery(subject), ct))
                : ApiProblems.SignInRequired());

        // Every save, or one work's (?workId=), as one JSON document: read and sent one save at a time, so an export
        // of any length holds one save (at most 1 MB) in memory.
        app.MapGet("/api/me/saves/export", async (Guid? workId, HttpContext http, IMediator mediator,
            TimeProvider clock, ILoggerFactory loggers, CancellationToken ct) =>
        {
            var subject = http.User.Subject();
            if (subject is null) return ApiProblems.SignInRequired();
            await using var saves = (await mediator.Send(new ExportMySavesQuery(subject, workId), ct))
                .GetAsyncEnumerator(ct);
            // Read the first one before the response starts, so a failure here still answers with a problem.
            var more = await saves.MoveNextAsync();
            http.Response.ContentType = "application/json; charset=utf-8";
            http.Response.Headers.ContentDisposition = workId is { } id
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

        // Every slot of every work, or of one work. Idempotent.
        group.MapDelete("", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var subject = http.User.Subject();
            if (subject is null) return ApiProblems.SignInRequired();
            await mediator.Send(new DeleteMySavesCommand(subject, null), ct);
            return Results.NoContent();
        });

        group.MapDelete("/{workId:guid}", async (Guid workId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var subject = http.User.Subject();
            if (subject is null) return ApiProblems.SignInRequired();
            await mediator.Send(new DeleteMySavesCommand(subject, workId), ct);
            return Results.NoContent();
        });

        group.MapGet("/{workId:guid}/{slot}", async (Guid workId, string slot, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
            http.User.Subject() is not { } subject ? ApiProblems.SignInRequired()
                : await mediator.Send(new GetMySaveQuery(subject, workId, slot), ct) is { } save ? Results.Ok(save) : NoSave());

        group.MapDelete("/{workId:guid}/{slot}", async (Guid workId, string slot, long revision, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
            http.User.Subject() is not { } subject ? ApiProblems.SignInRequired()
                : await mediator.Send(new DeleteMySaveCommand(subject, workId, slot, revision), ct) switch
                {
                    MySaveDeletion.Deleted => Results.NoContent(),
                    MySaveDeletion.Changed => ApiProblems.Problem(409, "conflict", "This save changed on another device."),
                    _ => NoSave()
                });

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

    private static IResult NoSave() => ApiProblems.Problem(404, "save-not-found", "There is no save here.");

    private static void WriteSave(Utf8JsonWriter writer, SaveExportItem row)
    {
        writer.WriteStartObject();
        writer.WriteString("workId", row.WorkId);
        writer.WriteString("workTitle", row.WorkTitle);
        writer.WriteString("slot", row.Slot);
        writer.WriteNumber("revision", row.Revision);
        writer.WriteString("updatedAt", row.UpdatedAt);
        writer.WritePropertyName("data");
        writer.WriteRawValue(row.DataJson, skipInputValidation: true);
        writer.WriteEndObject();
    }
}
