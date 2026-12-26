using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Activity;
using MediatR;

namespace Ayrport.Api.Endpoints;

/// <summary>What the shared notifications page reads: what happened that is about the signed-in person.</summary>
public static class NotificationEndpoints
{
    /// <param name="Ids">The entries that were opened; all of them without it.</param>
    private sealed record ReadBody(IReadOnlyList<Guid>? Ids = null);

    public static void Map(WebApplication app)
    {
        var notifications = app.MapGroup("/api/notifications").RequireAuthorization().LimitNotifications();
        notifications.MapGet("", async (string? cursor, bool? unread, string? kind, HttpContext http, IMediator mediator,
            CancellationToken ct) => http.User.Subject() is { } subject
                ? Results.Ok(await mediator.Send(new ListNotificationsQuery(subject, cursor, unread ?? false,
                    kind?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)), ct))
                : ApiProblems.SignInRequired());
        notifications.MapGet("/count", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
            http.User.Subject() is { } subject
                ? Results.Ok(new { count = await mediator.Send(new CountNewNotificationsQuery(subject), ct) })
                : ApiProblems.SignInRequired());
        notifications.MapPost("/seen", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            if (http.User.Subject() is not { } subject) return ApiProblems.SignInRequired();
            await mediator.Send(new SeeNotificationsCommand(subject), ct);
            return Results.NoContent();
        });
        notifications.MapPost("/read", async (ReadBody? body, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            if (http.User.Subject() is not { } subject) return ApiProblems.SignInRequired();
            await mediator.Send(new ReadNotificationsCommand(subject, body?.Ids), ct);
            return Results.NoContent();
        });
    }
}
