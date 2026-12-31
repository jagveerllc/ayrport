using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Previews;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Api.Endpoints;

public static class PreviewEndpoints
{
    public sealed record ShowBody([property: System.Text.Json.Serialization.JsonRequired] bool Shown);

    public static void MapPreviewEndpoints(this WebApplication app)
    {
        app.MapGet("/api/explore", async (HttpContext http, int? limit, string? cursor, string? sort,
            bool? includeMature, bool? following, string? hide, ISender sender, CancellationToken ct) =>
        {
            var page = await sender.Send(new ExploreQuery(http.User.Subject(), limit ?? 8, cursor, null,
                sort ?? FeedSorts.Random, includeMature == true, following == true, hide?.Split(',')), ct);
            return page is null
                ? ApiProblems.Invalid("Use a limit from 1 to 20, a known sort and hide, and a valid cursor.")
                : Results.Ok(page);
        }).LimitCatalog();
        app.MapPut("/api/explore/seen/{cardId:guid}", async (HttpContext http, Guid cardId, ISender sender, CancellationToken ct) =>
        {
            if (http.User.Subject() is not { } subject) return Results.Unauthorized();
            await sender.Send(new MarkCardSeenCommand(subject, cardId), ct);
            return Results.NoContent();
        }).RequireAuthorization().LimitSeenCards();
        app.MapDelete("/api/explore/seen", async (HttpContext http, ISender sender, CancellationToken ct) =>
        {
            if (http.User.Subject() is not { } subject) return Results.Unauthorized();
            await sender.Send(new ForgetSeenCardsCommand(subject), ct);
            return Results.NoContent();
        }).RequireAuthorization().LimitPlayerData();
        app.MapGet("/api/explore/daily", async (HttpContext http, ISender sender, CancellationToken ct) =>
            Results.Ok(await sender.Send(new DailyChallengeQuery(http.User.Subject()), ct)))
            .LimitCatalog();

        const string route = "/works/{workId:guid}/previews";
        app.MapGet("/api" + route, async (HttpContext http, Guid workId, ISender sender, CancellationToken ct) =>
        {
            var page = await sender.Send(new ExploreQuery(http.User.Subject(), 20, null, workId), ct);
            return page is null ? ApiProblems.NotFound() : Results.Ok(page.Items);
        }).LimitCatalog();

        app.MapGet("/api" + route + "/progress", async (HttpContext http, Guid workId, ISender sender, CancellationToken ct) =>
            http.User.Subject() is { } subject && await sender.Send(new ReadPreviewProgressQuery(subject, workId), ct) is { } progress
                ? Results.Ok(progress) : ApiProblems.NotFound()).RequireAuthorization().LimitPlayerData();

        // The previews are in the title's file. Studio only says which of them Explore shows.
        var studio = app.MapGroup("/api/workspaces/{workspaceId}" + route).RequireAuthorization();
        studio.MapGet("", async (HttpContext http, string workspaceId, Guid workId, Guid? release, ISender sender, CancellationToken ct) =>
            StudioProblems.Answer(await sender.Send(new ListStudioPreviewsQuery(http.User.Subject(), workspaceId, workId, release), ct)))
            .AllowKeys(AgentScopes.Read).LimitCatalog();
        studio.MapPut("/{preview}", async (HttpContext http, string workspaceId, Guid workId, string preview, Guid? release,
            ShowBody body, ISender sender, CancellationToken ct) =>
            StudioProblems.Answer(await sender.Send(new ShowPreviewCommand(http.User.Subject(), workspaceId, workId, preview, body.Shown,
                DraftOnly: http.DraftOnly(), release), ct)))
            .AllowKeys(AgentScopes.Write).LimitEdits();
    }
}
