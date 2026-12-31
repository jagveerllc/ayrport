using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Asks;
using Ayrport.Application.Works;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/works/{workId}/draft/asks</c>'s body. <paramref name="Model"/> is one of
/// <c>settings.ai.models</c> of <c>/api/config</c>, or null for the default. A picture and a voice have their own.
/// </summary>
public sealed record StartAskBody(AskKind Kind, string? Brief, Guid Revision, string ReleaseRevision, string? Model = null, AskPoint? Point = null,
    AskOpenFile? Open = null, AskPicture? Picture = null, AskVoice? Voice = null);

public sealed record AskOutcomeBody(AskOutcome Outcome);

/// <summary>What people ask the AI model for a draft in Studio. Keys and assistants write themselves.</summary>
public static class AskEndpoints
{
    public static void Map(RouteGroupBuilder draft)
    {
        var asks = draft.MapGroup("/asks").AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "private, no-store";
            return await next(context);
        });
        asks.MapGet("", async (string workspaceId, Guid workId, HttpContext http, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new GetAsksQuery(http.User.Subject(), workspaceId, workId), ct) is { } all ? Results.Ok(all) : ApiProblems.NotFound()).LimitEdits();
        asks.MapPost("", async (string workspaceId, Guid workId, StartAskBody body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new StartAskCommand(http.User.Subject(), workspaceId, workId, body.Kind, body.Brief ?? "", body.Revision,
                body.ReleaseRevision, body.Model, body.Point, body.Open, body.Picture, body.Voice), ct);
            return result.Outcome == DraftOutcome.Ok
                ? Results.Accepted($"/api/workspaces/{Uri.EscapeDataString(workspaceId)}/works/{workId}/draft/asks/{result.Value!.Id}", result.Value)
                : DraftEndpoints.Problem(result.Outcome);
        }).WithMetadata(new RequestSizeLimitAttribute(32 * 1024)).LimitAiRequests();
        asks.MapGet("/{askId:guid}", async (string workspaceId, Guid workId, Guid askId, HttpContext http, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new GetAskQuery(http.User.Subject(), workspaceId, workId, askId), ct) is { } ask ? Results.Ok(ask) : ApiProblems.NotFound()).LimitEdits();
        asks.MapPut("/{askId:guid}/outcome", async (string workspaceId, Guid workId, Guid askId, AskOutcomeBody body, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
            await mediator.Send(new DecideAskCommand(http.User.Subject(), workspaceId, workId, askId, body.Outcome), ct) ? Results.NoContent() : ApiProblems.NotFound()).LimitEdits();
        asks.MapDelete("/{askId:guid}", async (string workspaceId, Guid workId, Guid askId, HttpContext http, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new StopAskCommand(http.User.Subject(), workspaceId, workId, askId), ct) ? Results.NoContent() : ApiProblems.NotFound()).LimitEdits();
    }
}
