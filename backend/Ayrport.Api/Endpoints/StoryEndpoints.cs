using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Api.Endpoints;

public static class StoryEndpoints
{
    public static void MapStoryEndpoints(this WebApplication app)
    {
        var stories = app.MapGroup("/api/stories").LimitCatalog();
        stories.MapGet("", async (string? cursor, string? q, string? sort, string[]? label, string? language,
            int? minMinutes, int? maxMinutes, bool? narrated, bool? includeMature, bool? featured,
            HttpContext http, StoryOptions options, IMediator mediator, CancellationToken ct) =>
        {
            if (!options.Reading || !options.Discovery) return ApiProblems.NotFound();
            var filter = new StoryFilter(language, minMinutes, maxMinutes, narrated);
            var titles = await mediator.Send(new ListCatalogQuery(http.User.Subject(), cursor, q, label, sort, Story: filter,
                IncludeMature: includeMature == true, Featured: featured == true), ct);
            return titles is null
                ? ApiProblems.Problem(503, "catalog-unavailable", "Stories are unavailable right now. Try again later.")
                : Results.Ok(titles);
        }).AllowKeys(AgentScopes.Read);

        stories.MapGet("/{gameId:guid}", async (Guid gameId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var read = await mediator.Send(new GetGameDetailsQuery(http.User.Subject(), gameId,
                http.Request.Query["preview"] == "true", PublicationKinds.Story), ct);
            return read.Game is null ? ApiProblems.Unavailable(read.Decision) : Results.Ok(read.Game);
        });

        app.MapGet("/api/continue", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var cards = await mediator.Send(new ContinueReadingQuery(http.User.Subject()), ct);
            return cards is null ? ApiProblems.SignInRequired() : Results.Ok(cards);
        }).RequireAuthorization().LimitCatalog();
    }
}
