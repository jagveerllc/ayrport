using System.Text.Json;
using System.Text.Json.Serialization;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Ayrport.Application.Workspaces;
using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Access;
using Ayrport.Application.GameServices;
using Ayrport.Application.Publishing;

namespace Ayrport.Api.Endpoints;

public sealed record CreateGameBody(string? Slug, string? Title, string? Description,
    string? Kind = null, WorkMetadata? Work = null,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string>? Labels = null, JsonElement? InitialDraft = null);

/// <summary>
/// Games: the studio's drafts (create and list) and players' views (a game's card and the public catalog). The rules
/// are in the Application handlers; this maps their outcomes.
/// </summary>
public static class GameEndpoints
{
    internal static IResult CreationResponse(string workspaceId, DraftCreationResult result) =>
        result.Decision switch
        {
            DraftCreationDecision.Created => Results.Created(
                $"/api/workspaces/{workspaceId}/games/{result.Game!.Id}", result.Game),
            DraftCreationDecision.NotFound => ApiProblems.NotFound(),
            DraftCreationDecision.Forbidden => StudioProblems.For(StudioOutcome.Forbidden),
            DraftCreationDecision.PublisherOffline => StudioProblems.For(StudioOutcome.PublisherOffline),
            DraftCreationDecision.QuotaExceeded => ApiProblems.Problem(402, "quota-exceeded",
                "This workspace has as many titles as its plan allows.", links: AccountPages.Upgrade),
            DraftCreationDecision.StorageFull => ApiProblems.Problem(402, "storage-quota-exceeded",
                "The workspace storage limit has been reached."),
            DraftCreationDecision.SlugConflict => ApiProblems.Problem(409, "game-slug-conflict",
                "That slug is already in use. Choose another."),
            DraftCreationDecision.CreateConflict =>
                ApiProblems.Problem(409, "game-create-conflict",
                    "Another draft was created at the same moment. Try again."),
            _ => ApiProblems.SignInRequired()
        };

    public static void MapGameEndpoints(this WebApplication app)
    {
        var studio = app.MapGroup("/api/workspaces/{workspaceId}/games").RequireAuthorization();
        studio.MapPost("", async (string workspaceId, CreateGameBody? body, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            Guid? requestId = null;
            if (http.Request.Headers.TryGetValue("Idempotency-Key", out var key))
            {
                if (!Guid.TryParseExact(key, "D", out var id) || id == Guid.Empty)
                    return ApiProblems.Invalid("Use a UUID for the creation request.");
                requestId = id;
            }
            if (body?.InitialDraft is not null && (http.User.IsKey() || http.User.AgentId() != null))
                return ApiProblems.NotFound();
            var result = await mediator.Send(new CreateGameCommand(http.User.Subject(), workspaceId,
                body?.Slug, body?.Title ?? "", body?.Description ?? "", body?.Kind ?? PublicationKinds.Game, body?.Work,
                body?.Labels, RequestId: requestId, InitialDraft: body?.InitialDraft), ct);
            return CreationResponse(workspaceId, result);
        }).AllowKeys(AgentScopes.Write).LimitTitleChanges();

        studio.MapGet("", async (string workspaceId, string? q, string? kind, string? state, string? audience,
            string? cursor, int? page, int? limit, HttpContext http, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new PageWorkspaceGamesQuery(http.User.Subject(), workspaceId, q, kind, state, audience,
                cursor, page, limit), ct) is { } titles
                ? Results.Ok(titles) : ApiProblems.NotFound()).AllowKeys(AgentScopes.Read);

        app.MapGet("/api/games/{gameId:guid}", async (Guid gameId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var read = await mediator.Send(new GetGameDetailsQuery(http.User.Subject(), gameId,
                http.Request.Query["preview"] == "true"), ct);
            return read.Game is null ? ApiProblems.Unavailable(read.Decision) : Results.Ok(read.Game);
        }).LimitCatalog();

        // The game's scoreboards for its page: totals and the caller's own best, with the game's own access.
        app.MapGet("/api/games/{gameId:guid}/scores", async (Guid gameId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var boards = await mediator.Send(new ListGameBoardsQuery(http.User.Subject(), gameId), ct);
            if (boards is null) return ApiProblems.NotFound();
            return Results.Ok(boards);
        }).LimitCatalog();

        // The game's achievements for its page: unlock rates among recent players, and the caller's own unlocks.
        app.MapGet("/api/games/{gameId:guid}/achievements", async (Guid gameId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var achievements = await mediator.Send(new ListGameAchievementsQuery(http.User.Subject(), gameId), ct);
            if (achievements is null) return ApiProblems.NotFound();
            return Results.Ok(achievements);
        }).LimitCatalog();

        // "More like this" on the game's page: other catalog games sharing a genre, with the game's own access.
        app.MapGet("/api/games/{gameId:guid}/similar", async (Guid gameId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var similar = await mediator.Send(new ListSimilarGamesQuery(http.User.Subject(), gameId), ct);
            if (similar.Decision != AccessDecision.Allowed)
                return ApiProblems.NotFound();
            return similar.Games is null
                ? ApiProblems.Problem(503, "catalog-unavailable", "Games are unavailable right now. Try again later.")
                : Results.Ok(similar.Games);
        }).LimitCatalog();

        // A signed-in player's like (PUT) and taking it back (DELETE), for a game they may play.
        app.MapPut("/api/games/{gameId:guid}/like", (Guid gameId, HttpContext http, IMediator mediator,
            CancellationToken ct) => Like(gameId, true, http, mediator, ct)).LimitLikes();
        app.MapDelete("/api/games/{gameId:guid}/like", (Guid gameId, HttpContext http, IMediator mediator,
            CancellationToken ct) => Like(gameId, false, http, mediator, ct)).LimitLikes();

        // Cut over both actions as a unit. No direct write path remains while delegated selection is on.
        if (!app.Services.GetRequiredService<AdministrationOptions>().Enabled)
        {
            app.MapPut("/api/games/{gameId:guid}/featured", (Guid gameId, HttpContext http, ISender sender,
                CancellationToken ct) => Feature(gameId, true, http, sender, ct)).RequireAuthorization();
            app.MapDelete("/api/games/{gameId:guid}/featured", (Guid gameId, HttpContext http, ISender sender,
                CancellationToken ct) => Feature(gameId, false, http, sender, ct)).RequireAuthorization();
        }

        app.MapGet("/api/games", async (string? cursor, string? q, string[]? label, string? sort, string? mobile,
            string? controller, bool? includeMature, bool? featured, bool? following, string? category, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var games = await mediator.Send(new ListCatalogQuery(http.User.Subject(), cursor, q, label, sort, mobile,
                Controller: controller, IncludeMature: includeMature == true, Featured: featured == true,
                Following: following == true, Category: category), ct);
            return games is null
                ? ApiProblems.Problem(503, "catalog-unavailable", "Games are unavailable right now. Try again later.")
                : Results.Ok(games);
        }).LimitCatalog().AllowKeys(AgentScopes.Read);
    }

    private static async Task<IResult> Feature(Guid gameId, bool featured, HttpContext http, ISender sender,
        CancellationToken ct) =>
        await sender.Send(new FeatureTitleCommand(http.User.Subject(), gameId, featured), ct) switch
        {
            FeatureOutcome.Done => Results.NoContent(),
            FeatureOutcome.NotFeaturable => ApiProblems.Problem(409, "not-featurable",
                "Only a public game or story for a general audience, with a picture, can be on the first page."),
            _ => ApiProblems.NotFound()
        };

    private static async Task<IResult> Like(Guid gameId, bool like, HttpContext http, IMediator mediator,
        CancellationToken ct)
    {
        var result = await mediator.Send(new LikeGameCommand(http.User.Subject(), gameId, like), ct);
        return result.Decision switch
        {
            LikeDecision.Done => Results.Ok(result.Like),
            LikeDecision.SignInRequired => ApiProblems.SignInRequired(),
            _ => ApiProblems.NotFound()
        };
    }
}
