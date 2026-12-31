using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Measurement;
using System.Text.Json.Serialization;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Ayrport.Application.Workspaces;
using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;

namespace Ayrport.Api.Endpoints;

/// <summary>What isn't in the title's file. What is missing stays as it is.</summary>
public sealed record UpdateWorkBody(string? StateToken, WorkAudience? Audience = null,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string>? Labels = null, string? SupportUrl = null,
    bool? Download = null, bool? Paid = null, long? Price = null);

public sealed record SetPublicationBody(bool? Published, string? StateToken = null);
public sealed record DeleteWorkBody(string? Confirm);

/// <summary>
/// The studio's work (read, details and audience, publication, deletion). The rules are in the Application handlers;
/// this maps their outcomes.
/// </summary>
public static class PublicationEndpoints
{
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    public sealed record ListingBody(string Action, Guid? Release = null);

    public static void MapPublicationEndpoints(this WebApplication app)
    {
        var listing = app.MapGroup("/api/works/{workId:guid}/listing").RequireAuthorization()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024));
        listing.MapGet("", async (HttpContext http, Guid workId, ISender sender, CancellationToken ct) =>
            await sender.Send(new GetListing(http.User.Subject(), workId), ct) is { } result
                ? Results.Ok(result) : ApiProblems.NotFound()).LimitCatalog();
        listing.MapGet("/sales", async (HttpContext http, Guid workId, ISender sender, CancellationToken ct, int days = 30) =>
            await sender.Send(new GetTitleSales(http.User.Subject(), workId, days), ct) is { } sales
                ? Results.Ok(new { sales }) : ApiProblems.NotFound()).LimitCatalog();
        listing.MapPost("", async (HttpContext http, Guid workId, ListingBody body, ISender sender, CancellationToken ct) =>
            body.Action is not ("offer" or "pause") ? throw new RuleException(400, "Choose offer or pause.")
            : await sender.Send(new ChangeListing(http.User.Subject(), workId, body.Action == "offer", body.Release), ct) is { } result
                ? Results.Ok(result) : ApiProblems.NotFound()).LimitTitleChanges();

        var studio = app.MapGroup("/api/workspaces/{workspaceId}/works").RequireAuthorization();

        studio.MapGet("/{workId:guid}", async (string workspaceId, Guid workId, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
            StudioProblems.Answer(await mediator.Send(new GetStudioWorkQuery(http.User.Subject(), workspaceId, workId), ct))).AllowKeys(AgentScopes.Read);

        studio.MapPut("/{workId:guid}", async (string workspaceId, Guid workId, UpdateWorkBody? body,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
            http.User.IsKey() && (body?.Paid is not null || body?.Price is not null)
                ? throw new RuleException(403, "An API key can’t change what a title costs. Its owner does that in Studio.")
            : StudioProblems.Answer(await mediator.Send(new UpdateWorkCommand(http.User.Subject(), workspaceId, workId, body?.Audience,
                body?.StateToken, body?.Labels, body?.SupportUrl, body?.Download, body?.Paid, body?.Price,
                DraftOnly: http.DraftOnly()), ct)))
            .AllowKeys(AgentScopes.Write).LimitTitleChanges();

        studio.MapPut("/{workId:guid}/publication", async (string workspaceId, Guid workId,
            SetPublicationBody? body, HttpContext http, IMediator mediator, CancellationToken ct) =>
            StudioProblems.Answer(await mediator.Send(new SetPublicationCommand(http.User.Subject(), workspaceId, workId,
                body?.Published, body?.StateToken, ByKey: http.User.IsKey()), ct))).MeasureOnSuccess("publication_completed", (answer, _) => answer is StudioWorkView { IsPublished: true })
            .AllowKeys(AgentScopes.Publish).LimitTitleChanges();

        studio.MapPost("/return", async (string workspaceId, HttpContext http, ISender sender, CancellationToken ct) =>
            StudioProblems.Answer(await sender.Send(new RestorePublicationsCommand(http.User.Subject(), workspaceId), ct)));

        // Deleting a work: its slug as `confirm`, like deleting your data takes your address.
        studio.MapPost("/{workId:guid}/delete", async (string workspaceId, Guid workId, DeleteWorkBody? body,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new DeleteWorkCommand(http.User.Subject(), workspaceId, workId, body?.Confirm), ct)
                switch
                {
                    WorkDeletionOutcome.Deleted => Results.NoContent(),
                    WorkDeletionOutcome.RoleNotAllowed =>
                        ApiProblems.Problem(403, "role-not-allowed",
                            "Only an Owner or Admin of this workspace can delete a title."),
                    WorkDeletionOutcome.Hidden => StudioProblems.For(StudioOutcome.Hidden),
                    WorkDeletionOutcome.ConfirmationMismatch => ApiProblems.Problem(400, "confirmation-mismatch",
                        "Type the title's slug exactly to confirm."),
                    _ => ApiProblems.NotFound()
                }).LimitTitleChanges();
    }
}
