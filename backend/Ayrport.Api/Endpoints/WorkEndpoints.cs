using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Works;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

/// <summary>The mixed catalog of public works, the works and collections a person saved, and the works they bought.</summary>
public static class WorkEndpoints
{
    public static void Map(WebApplication app)
    {
        var works = app.MapGroup("/api/works").LimitCatalog();
        works.MapGet("", async (string? kind, string? q, string? cursor, string? language, string? sort,
            string? maker, bool? following, string[]? label, string? category, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            return await mediator.Send(new ListWorksQuery(http.User.Subject(), kind, q, cursor, language,
                sort ?? WorkSorts.New, maker, following == true, label, Category: category), ct) is { } page ? Results.Ok(page) : ApiProblems.NotFound();
        }).AllowKeys(AgentScopes.Read);
        app.MapGet("/api/workspaces/{workspaceId}/team-works", async (string workspaceId, string? kind, string? q,
            string? cursor, string? language, string? sort, string[]? label, bool? mobile, bool? controller, string? category,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            return await mediator.Send(new ListWorksQuery(http.User.Subject(), kind, q, cursor, language,
                sort ?? WorkSorts.New, Labels: label, MobileFriendly: mobile == true, Controller: controller == true,
                Team: workspaceId, Category: category), ct) is { } page ? Results.Ok(page) : ApiProblems.NotFound();
        }).RequireAuthorization().LimitCatalog().AllowKeys(AgentScopes.Read);
        works.MapPost("/resolve", async (Guid[] ids, HttpContext http, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ResolveWorksQuery(http.User.Subject(), ids), ct))).WithMetadata(new RequestSizeLimitAttribute(8192));

        app.MapGet("/api/purchases", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListPurchasedQuery(http.User.Subject()), ct))).RequireAuthorization().LimitPlayerData();

        var saved = app.MapGroup("/api/bookmarks").RequireAuthorization().LimitPlayerData();
        saved.MapGet("", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListBookmarksQuery(http.User.Subject()), ct)));
        saved.MapPut("/{id:guid}", async (Guid id, HttpContext http, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new SaveBookmarkCommand(http.User.Subject(), id), ct) switch
            {
                BookmarkOutcome.Ok => Results.NoContent(),
                BookmarkOutcome.LimitReached => ApiProblems.Problem(409, "bookmark-limit",
                    $"You can save up to {SaveBookmarkCommandHandler.MaxBookmarks} works. Remove one first."),
                _ => ApiProblems.NotFound()
            });
        saved.MapDelete("/{id:guid}", async (Guid id, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            await mediator.Send(new RemoveBookmarkCommand(http.User.Subject(), id), ct);
            return Results.NoContent();
        });
        saved.MapGet("/collections", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
            Results.Ok(await mediator.Send(new ListSavedCollectionsQuery(http.User.Subject()), ct)));
        saved.MapPut("/collections/{id:guid}", async (Guid id, HttpContext http, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new KeepCollectionCommand(http.User.Subject(), id), ct) switch
            {
                BookmarkOutcome.Ok => Results.NoContent(),
                BookmarkOutcome.LimitReached => ApiProblems.Problem(409, "bookmark-limit",
                    $"You can save up to {KeepCollectionCommandHandler.MaxCollections} collections. Remove one first."),
                _ => ApiProblems.NotFound()
            });
        saved.MapDelete("/collections/{id:guid}", async (Guid id, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            await mediator.Send(new DropCollectionCommand(http.User.Subject(), id), ct);
            return Results.NoContent();
        });
    }
}
