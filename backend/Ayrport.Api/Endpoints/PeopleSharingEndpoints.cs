using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Sharing;
using Jagveer.Platform.Runtime.RateLimits;
using MediatR;

namespace Ayrport.Api.Endpoints;

public sealed record ShareInvitationBody(string? Email, DateTimeOffset? ExpiresAt);
public sealed record ShareInvitationAnswerBody(string? Token);

/// <summary>
/// The People audience. Editors share a work with a person by email, as an invitation link;
/// they list and revoke shares by an opaque id. An email is never looked up, so the answer doesn't depend on whether
/// the address has an account, and a person's subject is never shown. Recipients list, accept and decline the invitations addressed to their verified email.
/// </summary>
public static class PeopleSharingEndpoints
{
    public static void MapPeopleSharingEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/workspaces/{workspaceId}/works/{workId:guid}/people")
            .RequireAuthorization();

        group.MapGet("", async (string workspaceId, Guid workId, HttpContext http, IMediator mediator,
            CancellationToken ct) => Answer(http, await mediator.Send(
                new ListPeopleSharesQuery(http.User.Caller().Subject, workspaceId, workId), ct)));

        group.MapDelete("/{shareId:guid}", async (string workspaceId, Guid workId, Guid shareId, HttpContext http,
            IMediator mediator, CancellationToken ct) => Answer(http, await mediator.Send(
                new RevokePeopleShareCommand(http.User.Caller().Subject, workspaceId, workId, shareId), ct)));

        group.MapGet("/invitations", async (string workspaceId, Guid workId, HttpContext http, IMediator mediator,
            CancellationToken ct) => Answer(http, await mediator.Send(
                new ListShareInvitationsQuery(http.User.Caller().Subject, workspaceId, workId), ct)));

        group.MapPost("/invitations", async (string workspaceId, Guid workId, ShareInvitationBody? body,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new CreateShareInvitationCommand(http.User.Caller(), workspaceId,
                workId, body?.Email, body?.ExpiresAt), ct);
            if (result.Outcome != ShareOutcome.Ok)
                return Problem(http, result);
            return Results.Created((string?)null, result.Value);
        }).LimitSensitive();

        group.MapPost("/invitations/{invitationId:guid}/renew", async (string workspaceId, Guid workId,
            Guid invitationId, HttpContext http, IMediator mediator, CancellationToken ct) => Answer(http,
            await mediator.Send(new RenewShareInvitationCommand(http.User.Caller().Subject, workspaceId, workId,
                invitationId), ct))).LimitSensitive();

        group.MapDelete("/invitations/{invitationId:guid}", async (string workspaceId, Guid workId,
            Guid invitationId, HttpContext http, IMediator mediator, CancellationToken ct) => Answer(http,
            await mediator.Send(new WithdrawShareInvitationCommand(http.User.Caller().Subject, workspaceId, workId,
                invitationId), ct)));

        app.MapGet("/api/me/shares", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListMySharesQuery(http.User.Caller()), ct))).RequireAuthorization();

        var received = app.MapGroup("/api/share-invitations").RequireAuthorization();

        received.MapGet("", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListMyShareInvitationsQuery(http.User.Caller()), ct)));

        received.MapPost("/{invitationId:guid}/accept", async (Guid invitationId, ShareInvitationAnswerBody? body,
            HttpContext http, IMediator mediator, CancellationToken ct) => Answer(http, await mediator.Send(
                new AcceptShareInvitationCommand(http.User.Caller(), invitationId, body?.Token), ct)))
            .LimitSensitive();

        received.MapPost("/{invitationId:guid}/decline", async (Guid invitationId, ShareInvitationAnswerBody? body,
            HttpContext http, IMediator mediator, CancellationToken ct) => Answer(http, await mediator.Send(
                new DeclineShareInvitationCommand(http.User.Caller(), invitationId, body?.Token), ct)))
            .LimitSensitive();

        received.MapPost("/{invitationId:guid}/ask", async (Guid invitationId, HttpContext http, IMediator mediator,
            CancellationToken ct) => Answer(http, await mediator.Send(
                new AskForInvitationCommand(http.User.Caller(), invitationId), ct))).LimitSensitive();
    }

    /// <summary>200 with the value (204 for a change without one), or the outcome's problem.</summary>
    private static IResult Answer<T>(HttpContext http, ShareResult<T> result)
    {
        if (result.Outcome != ShareOutcome.Ok)
            return Problem(http, result);
        return result.Value is bool ? Results.NoContent() : Results.Ok(result.Value);
    }

    private static IResult Problem<T>(HttpContext http, ShareResult<T> result)
    {
        var (status, code, detail) = ShareProblems.For(result.Outcome, result.Message);
        return ApiProblems.Problem(status, code, detail);
    }
}
