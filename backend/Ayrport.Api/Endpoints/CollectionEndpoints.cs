using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Media;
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
        CollectionEntry[]? Items, Guid? CoverId, string? Color, long Revision);

    private const string KeyMayNotSave = "This key can't save collections any more.";
    private const string KeyMayNotShare = "Sharing a collection, or changing a shared one, needs a key that may write and publish.";

    public static void Map(WebApplication app)
    {
        var collections = app.MapGroup("/api/collections").LimitCatalog().AddEndpointFilter(RefuseTeamKeysAsync);
        collections.MapGet("", async (string? q, string? kind, string? color, string? maker, bool? mine, bool? following, string? sort,
            string? cursor, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            return await mediator.Send(new ListCollectionsQuery(http.User.Subject(), q, kind, color, maker, mine == true,
                following == true, sort ?? CollectionSorts.New, cursor), ct) is { } page ? Results.Ok(page) : ApiProblems.NotFound();
        }).AllowKeys(AgentScopes.Read);
        collections.MapPost("/resolve", async (Guid[] ids, HttpContext http, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ResolveCollectionsQuery(http.User.Subject(), ids), ct))).WithMetadata(new RequestSizeLimitAttribute(8192));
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
                return ApiProblems.Problem(403, "insufficient-scope", KeyMayNotSave);
            var result = await mediator.Send(new SaveCollectionCommand(http.User.Subject(), id, body.Title,
                body.Introduction, body.Visibility, body.Items, body.CoverId, body.Color, body.Revision, grant is { CanPublish: false }), ct);
            return result.Outcome switch
            {
                CollectionOutcome.Ok => Results.Ok(result.Value),
                CollectionOutcome.Conflict => ApiProblems.Problem(409, "collection-conflict",
                    "The collection changed. Reload it."),
                CollectionOutcome.LimitReached => ApiProblems.Problem(409, "collection-limit",
                    $"You can keep up to {SaveCollectionCommandHandler.MaxCollections} collections."),
                CollectionOutcome.WorkUnavailable => ApiProblems.Problem(409, "work-unavailable",
                    "A work in this collection is no longer available. Remove it and save again."),
                CollectionOutcome.PublishNeeded => ApiProblems.Problem(403, "insufficient-scope", KeyMayNotShare),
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
        MapCovers(app);
    }

    private static void MapCovers(WebApplication app)
    {
        var covers = app.MapGroup("/api/collections/{id:guid}/cover").AddEndpointFilter(RefuseTeamKeysAsync);
        covers.MapPut("", async (Guid id, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var grant = AgentGrant.Of(http.User);
            if (grant is { CanWrite: false }) return ApiProblems.Problem(403, "insufficient-scope", KeyMayNotSave);
            MediaUploadForm.Upload form;
            try { form = await MediaUploadForm.ReadAsync(http.Request, GameMediaLimits.MaxBytes, ct); }
            catch (MediaUploadForm.TooLargeException) { return GameMediaEndpoints.TooLarge(); }
            var result = await mediator.Send(new UploadCollectionCoverCommand(http.User.Subject(), id, form.AltText, form.Content,
                grant is { CanPublish: false }), ct);
            return result.Outcome == MediaOutcome.Ok ? Results.Accepted($"/api/collections/{id}", result.Value) : Problem(result);
        }).RequireAuthorization().AllowKeys(AgentScopes.Write).LimitMediaUploads()
            .WithMetadata(new RequestSizeLimitAttribute(GameMediaLimits.MaxBytes + MediaUploadForm.FormOverheadBytes));
        covers.MapDelete("", async (Guid id, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var grant = AgentGrant.Of(http.User);
            if (grant is { CanWrite: false }) return ApiProblems.Problem(403, "insufficient-scope", KeyMayNotSave);
            var outcome = await mediator.Send(new RemoveCollectionCoverCommand(http.User.Subject(), id, grant is { CanPublish: false }), ct);
            return outcome == MediaOutcome.Ok ? Results.NoContent() : Problem(new MediaResult<CoverUpload>(outcome));
        }).RequireAuthorization().AllowKeys(AgentScopes.Write).LimitEdits();
        covers.MapMethods("/{pictureId:guid}/{rendition}", [HttpMethods.Get, HttpMethods.Head], async (Guid id, Guid pictureId,
            string rendition, HttpContext http, IMediator mediator, IGameMediaStorage storage, CancellationToken ct) =>
            await GameMediaEndpoints.ServeAsync(http, storage,
                await mediator.Send(new ReadCollectionCoverQuery(http.User.Subject(), id, pictureId, rendition), ct), ct))
            .AllowKeys(AgentScopes.Read).LimitMediaBytes();
    }

    private static IResult Problem(MediaResult<CoverUpload> result) => result.Outcome == MediaOutcome.PublishRequired
        ? ApiProblems.Problem(403, "insufficient-scope", KeyMayNotShare) : GameMediaEndpoints.Problem(result);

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
