using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Works;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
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
        var collections = app.MapGroup("/api/collections").LimitCatalog().AddEndpointFilter(RefuseTeamKeysAsync);
        collections.MapGet("", async (string? maker, HttpContext http, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListCollectionsQuery(http.User.Subject(), maker), ct))).AllowKeys(AgentScopes.Read);
        collections.MapGet("/{id:guid}", async (Guid id, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            return await mediator.Send(new GetCollectionQuery(http.User.Subject(), id), ct) is { } collection
                ? Results.Ok(collection) : ApiProblems.NotFound();
        }).AllowKeys(AgentScopes.Read);
        collections.MapPut("/{id:guid}", async (Guid id, CollectionBody body, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            // What the key's person may do now, not only what the key was made with.
            var grant = AgentGrant.Of(http.User);
            if (grant is { CanWrite: false })
                return ApiProblems.Problem(403, "insufficient-scope", "This key can't save collections any more.");
            var result = await mediator.Send(new SaveCollectionCommand(http.User.Subject(), id, body.Title,
                body.Introduction, body.Visibility, body.Items, body.CoverId, body.Revision, grant is { CanPublish: false }), ct);
            return result.Outcome switch
            {
                CollectionOutcome.Ok => Results.Ok(result.Value),
                CollectionOutcome.Conflict => ApiProblems.Problem(409, "collection-conflict",
                    "The collection changed. Reload it."),
                CollectionOutcome.LimitReached => ApiProblems.Problem(409, "collection-limit",
                    $"You can keep up to {SaveCollectionCommandHandler.MaxCollections} collections."),
                CollectionOutcome.WorkUnavailable => ApiProblems.Problem(409, "work-unavailable",
                    "A work in this collection is no longer available. Remove it and save again."),
                CollectionOutcome.PublishNeeded => ApiProblems.Problem(403, "insufficient-scope",
                    "Sharing a collection, or changing a shared one, needs a key that may write and publish."),
                _ => ApiProblems.NotFound()
            };
        }).RequireAuthorization().AllowKeys(AgentScopes.Write).LimitEdits()
            .WithMetadata(new RequestSizeLimitAttribute(128 * 1024));
        collections.MapDelete("/{id:guid}", async (Guid id, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            await mediator.Send(new DeleteCollectionCommand(http.User.Subject(), id), ct);
            return Results.NoContent();
        }).RequireAuthorization().LimitEdits();
    }

    /// <summary>
    /// A key opens one workspace, and collections belong to a person. So only a key of their Personal workspace reaches
    /// them, and a Team's key never shows or changes what its maker keeps for themselves.
    /// </summary>
    private static async ValueTask<object?> RefuseTeamKeysAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        AgentGrant.Of(context.HttpContext.User) is { Kind: not "personal" }
            ? ApiProblems.Problem(403, "insufficient-scope",
                "Collections belong to a person. Use a key made in your Personal workspace.")
            : await next(context);
}
