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

public sealed record UpdateGameBody(string? Title, string? Description, GameAudience? Audience,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string>? Labels, string? Controls = null, string[]? InputDevices = null, bool? MobileFriendly = null, string? DisplayMode = null,
    string? StateToken = null, WorkMetadata? Work = null, string? Kind = null,
    string[]? Tags = null, string? Suitability = null, string? ContentNotes = null, string? SupportUrl = null, string? Color = null,
    bool? Paid = null, long? Price = null)
{
    /// <summary>Null leaves the title's rating as it is.</summary>
    public ContentRating? Rating => Suitability is null && ContentNotes is null
        ? null : new(Suitability ?? "", ContentNotes?.Trim() ?? "");
}

public sealed record SetPublicationBody(bool? Published, PublicationTarget? Expected = null);
public sealed record DeleteGameBody(string? Confirm);

/// <summary>
/// The studio's game (read, details and audience, publication, deletion). The rules are in the Application handlers;
/// this maps their outcomes.
/// </summary>
public static class PublicationEndpoints
{
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    public sealed record ListingBody(string Action, Guid? Release = null);

    public static void MapPublicationEndpoints(this WebApplication app)
    {
        var listing = app.MapGroup("/api/games/{gameId:guid}/listing").RequireAuthorization()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024));
        listing.MapGet("", async (HttpContext http, Guid gameId, ISender sender, CancellationToken ct) =>
            await sender.Send(new GetListing(http.User.Subject(), gameId), ct) is { } result
                ? Results.Ok(result) : ApiProblems.NotFound()).LimitCatalog();
        listing.MapGet("/sales", async (HttpContext http, Guid gameId, ISender sender, CancellationToken ct, int days = 30) =>
            await sender.Send(new GetTitleSales(http.User.Subject(), gameId, days), ct) is { } sales
                ? Results.Ok(new { sales }) : ApiProblems.NotFound()).LimitCatalog();
        listing.MapPost("", async (HttpContext http, Guid gameId, ListingBody body, ISender sender, CancellationToken ct) =>
            body.Action is not ("offer" or "pause") ? throw new RuleException(400, "Choose offer or pause.")
            : await sender.Send(new ChangeListing(http.User.Subject(), gameId, body.Action == "offer", body.Release), ct) is { } result
                ? Results.Ok(result) : ApiProblems.NotFound()).LimitTitleChanges();

        var studio = app.MapGroup("/api/workspaces/{workspaceId}/games").RequireAuthorization();

        studio.MapGet("/{gameId:guid}", async (string workspaceId, Guid gameId, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
            StudioProblems.Answer(await mediator.Send(new GetStudioGameQuery(http.User.Subject(), workspaceId, gameId), ct))).AllowKeys(AgentScopes.Read);

        studio.MapPut("/{gameId:guid}", async (string workspaceId, Guid gameId, UpdateGameBody? body,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
            http.User.IsKey() && (body?.Paid is not null || body?.Price is not null)
                ? throw new RuleException(403, "An API key can’t change what a title costs. Its owner does that in Studio.")
            : StudioProblems.Answer(await mediator.Send(new UpdateGameCommand(http.User.Subject(), workspaceId, gameId, body?.Title,
                body?.Description, body?.Audience, body?.StateToken, body?.Labels, body?.Controls,
                body?.InputDevices, body?.MobileFriendly, body?.DisplayMode, DraftOnly: http.DraftOnly(),
                Work: body?.Work, Kind: body?.Kind, Tags: body?.Tags, Rating: body?.Rating,
                SupportUrl: body?.SupportUrl, Color: body?.Color, Paid: body?.Paid, Price: body?.Price), ct)))
            .AllowKeys(AgentScopes.Write).LimitTitleChanges();

        studio.MapPut("/{gameId:guid}/publication", async (string workspaceId, Guid gameId,
            SetPublicationBody? body, HttpContext http, IMediator mediator, CancellationToken ct) =>
            StudioProblems.Answer(await mediator.Send(new SetPublicationCommand(http.User.Subject(), workspaceId, gameId,
                body?.Published, Target: body?.Expected, RequireTarget: http.User.IsKey()), ct))).MeasureOnSuccess("publication_completed", (answer, _) => answer is StudioGameView { IsPublished: true })
            .AllowKeys(AgentScopes.Publish).LimitTitleChanges();

        studio.MapPost("/return", async (string workspaceId, HttpContext http, ISender sender, CancellationToken ct) =>
            StudioProblems.Answer(await sender.Send(new RestorePublicationsCommand(http.User.Subject(), workspaceId), ct)));

        // Deleting a game: its slug as `confirm`, like deleting your data takes your address.
        studio.MapPost("/{gameId:guid}/delete", async (string workspaceId, Guid gameId, DeleteGameBody? body,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new DeleteGameCommand(http.User.Subject(), workspaceId, gameId, body?.Confirm), ct)
                switch
                {
                    GameDeletionOutcome.Deleted => Results.NoContent(),
                    GameDeletionOutcome.RoleNotAllowed =>
                        ApiProblems.Problem(403, "role-not-allowed",
                            "Only an Owner or Admin of this workspace can delete a title."),
                    GameDeletionOutcome.Hidden => StudioProblems.For(StudioOutcome.Hidden),
                    GameDeletionOutcome.ConfirmationMismatch => ApiProblems.Problem(400, "confirmation-mismatch",
                        "Type the game's slug exactly to confirm."),
                    _ => ApiProblems.NotFound()
                }).LimitTitleChanges();
    }
}
