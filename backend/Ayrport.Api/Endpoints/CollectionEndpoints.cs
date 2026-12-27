using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Works;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

/// <summary>Ordered lists of works with their owner's notes. A collection never gives access to a work.</summary>
public static class CollectionEndpoints
{
    private sealed record CollectionBody(string? Title, string? Introduction, string? Visibility,
        CollectionEntry[]? Items, Guid? CoverId, long Revision);

    public static void Map(WebApplication app)
    {
        var collections = app.MapGroup("/api/collections").LimitCatalog();
        collections.MapGet("", async (string? maker, HttpContext http, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListCollectionsQuery(http.User.Subject(), maker), ct)));
        collections.MapGet("/{id:guid}", async (Guid id, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            return await mediator.Send(new GetCollectionQuery(http.User.Subject(), id), ct) is { } collection
                ? Results.Ok(collection) : ApiProblems.NotFound();
        });
        collections.MapPut("/{id:guid}", async (Guid id, CollectionBody body, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new SaveCollectionCommand(http.User.Subject(), id, body.Title,
                body.Introduction, body.Visibility, body.Items, body.CoverId, body.Revision), ct);
            return result.Outcome switch
            {
                CollectionOutcome.Ok => Results.Ok(result.Value),
                CollectionOutcome.Conflict => ApiProblems.Problem(409, "collection-conflict",
                    "The collection changed. Reload it."),
                CollectionOutcome.LimitReached => ApiProblems.Problem(409, "collection-limit",
                    $"You can keep up to {SaveCollectionCommandHandler.MaxCollections} collections."),
                CollectionOutcome.WorkUnavailable => ApiProblems.Problem(409, "work-unavailable",
                    "A work in this collection is no longer available. Remove it and save again."),
                _ => ApiProblems.NotFound()
            };
        }).RequireAuthorization().LimitEdits().WithMetadata(new RequestSizeLimitAttribute(128 * 1024));
        collections.MapDelete("/{id:guid}", async (Guid id, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            await mediator.Send(new DeleteCollectionCommand(http.User.Subject(), id), ct);
            return Results.NoContent();
        }).RequireAuthorization().LimitEdits();
    }
}
