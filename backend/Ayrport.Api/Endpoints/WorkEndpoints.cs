using System.Text.Json;
using System.Text.Json.Serialization;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Ayrport.Application.Workspaces;
using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Access;
using Ayrport.Application.WorkServices;
using Ayrport.Application.Publishing;

namespace Ayrport.Api.Endpoints;

public sealed record CreateWorkBody(string? Slug, string? Title, string? Description,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string>? Labels = null, JsonElement? InitialDraft = null);

/// <summary>
/// Works: the studio's drafts (create and list) and players' views (a work's card and the public catalog). The rules
/// are in the Application handlers; this maps their outcomes.
/// </summary>
public static class WorkEndpoints
{
    internal static IResult CreationResponse(string workspaceId, DraftCreationResult result) =>
        result.Decision switch
        {
            DraftCreationDecision.Created => Results.Created(
                $"/api/workspaces/{workspaceId}/works/{result.Work!.Id}", result.Work),
            DraftCreationDecision.NotFound => ApiProblems.NotFound(),
            DraftCreationDecision.Forbidden => StudioProblems.For(StudioOutcome.Forbidden),
            DraftCreationDecision.PublisherOffline => StudioProblems.For(StudioOutcome.PublisherOffline),
            DraftCreationDecision.QuotaExceeded => ApiProblems.Problem(402, "quota-exceeded",
                "This workspace has as many titles as its plan allows.", links: AccountPages.Upgrade),
            DraftCreationDecision.StorageFull => ApiProblems.Problem(402, "storage-quota-exceeded",
                "The workspace storage limit has been reached."),
            DraftCreationDecision.SlugConflict => ApiProblems.Problem(409, "work-slug-conflict",
                "That slug is already in use. Choose another."),
            DraftCreationDecision.CreateConflict =>
                ApiProblems.Problem(409, "work-create-conflict",
                    "Another draft was created at the same moment. Try again."),
            _ => ApiProblems.SignInRequired()
        };

    public static void MapWorkEndpoints(this WebApplication app)
    {
        var studio = app.MapGroup("/api/workspaces/{workspaceId}/works").RequireAuthorization();
        studio.MapPost("", async (string workspaceId, CreateWorkBody? body, HttpContext http, IMediator mediator,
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
            var result = await mediator.Send(new CreateWorkCommand(http.User.Subject(), workspaceId,
                body?.Slug, body?.Title ?? "", body?.Description ?? "",
                body?.Labels, RequestId: requestId, InitialDraft: body?.InitialDraft), ct);
            return CreationResponse(workspaceId, result);
        }).AllowKeys(AgentScopes.Write).LimitTitleChanges();

        studio.MapGet("", async (string workspaceId, string? q, string? state, string? audience,
            string? cursor, int? page, int? limit, HttpContext http, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new PageWorkspaceWorksQuery(http.User.Subject(), workspaceId, q, state, audience,
                cursor, page, limit), ct) is { } titles
                ? Results.Ok(titles) : ApiProblems.NotFound()).AllowKeys(AgentScopes.Read);

        app.MapGet("/api/works/{workId:guid}", async (Guid workId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var read = await mediator.Send(new GetWorkDetailsQuery(http.User.Subject(), workId,
                http.Request.Query["preview"] == "true"), ct);
            return read.Work is null ? ApiProblems.Unavailable(read.Decision) : Results.Ok(read.Work);
        }).LimitCatalog();

        // The address of its page, /u/{handle}/{slug}. A handle that its maker had before leads there too.
        app.MapGet("/api/makers/{handle}/works/{slug}", async (string handle, string slug, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var read = await mediator.Send(new FindWorkDetailsQuery(http.User.Subject(), handle, slug), ct);
            return read.Work is null ? ApiProblems.Unavailable(read.Decision) : Results.Ok(read.Work);
        }).LimitCatalog();

        // The work's scoreboards for its page: totals and the caller's own best, with the work's own access.
        app.MapGet("/api/works/{workId:guid}/scores", async (Guid workId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var boards = await mediator.Send(new ListWorkBoardsQuery(http.User.Subject(), workId), ct);
            if (boards is null) return ApiProblems.NotFound();
            return Results.Ok(boards);
        }).LimitCatalog();

        // The work's achievements for its page: unlock rates among recent players, and the caller's own unlocks.
        app.MapGet("/api/works/{workId:guid}/achievements", async (Guid workId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var achievements = await mediator.Send(new ListWorkAchievementsQuery(http.User.Subject(), workId), ct);
            if (achievements is null) return ApiProblems.NotFound();
            return Results.Ok(achievements);
        }).LimitCatalog();

        // "More like this" on the work's page: other catalog works sharing a genre, with the work's own access.
        app.MapGet("/api/works/{workId:guid}/similar", async (Guid workId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var similar = await mediator.Send(new ListSimilarWorksQuery(http.User.Subject(), workId), ct);
            if (similar.Decision != AccessDecision.Allowed)
                return ApiProblems.NotFound();
            return similar.Works is null
                ? ApiProblems.Problem(503, "catalog-unavailable", "Games are unavailable right now. Try again later.")
                : Results.Ok(similar.Works);
        }).LimitCatalog();

        // A signed-in player's like (PUT) and taking it back (DELETE), for a work they may play.
        app.MapPut("/api/works/{workId:guid}/like", (Guid workId, HttpContext http, IMediator mediator,
            CancellationToken ct) => Like(workId, true, http, mediator, ct)).LimitLikes();
        app.MapDelete("/api/works/{workId:guid}/like", (Guid workId, HttpContext http, IMediator mediator,
            CancellationToken ct) => Like(workId, false, http, mediator, ct)).LimitLikes();

        // Cut over both actions as a unit. No direct write path remains while delegated selection is on.
        if (!app.Services.GetRequiredService<AdministrationOptions>().Enabled)
        {
            app.MapPut("/api/works/{workId:guid}/featured", (Guid workId, HttpContext http, ISender sender,
                CancellationToken ct) => Feature(workId, true, http, sender, ct)).RequireAuthorization();
            app.MapDelete("/api/works/{workId:guid}/featured", (Guid workId, HttpContext http, ISender sender,
                CancellationToken ct) => Feature(workId, false, http, sender, ct)).RequireAuthorization();
        }

        app.MapGet("/api/works", async (string? cursor, string? q, string[]? label, string? sort, string? mobile,
            string? controller, bool? includeMature, bool? featured, bool? following, string? category, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var works = await mediator.Send(new ListCatalogQuery(http.User.Subject(), cursor, q, label, sort, mobile,
                Controller: controller, IncludeMature: includeMature == true, Featured: featured == true,
                Following: following == true, Category: category), ct);
            return works is null
                ? ApiProblems.Problem(503, "catalog-unavailable", "Games are unavailable right now. Try again later.")
                : Results.Ok(works);
        }).LimitCatalog().AllowKeys(AgentScopes.Read);
    }

    private static async Task<IResult> Feature(Guid workId, bool featured, HttpContext http, ISender sender,
        CancellationToken ct) =>
        await sender.Send(new FeatureTitleCommand(http.User.Subject(), workId, featured), ct) switch
        {
            FeatureOutcome.Done => Results.NoContent(),
            FeatureOutcome.NotFeaturable => ApiProblems.Problem(409, "not-featurable",
                "Only a public game or story for a general audience, with a picture, can be on the first page."),
            _ => ApiProblems.NotFound()
        };

    private static async Task<IResult> Like(Guid workId, bool like, HttpContext http, IMediator mediator,
        CancellationToken ct)
    {
        var result = await mediator.Send(new LikeWorkCommand(http.User.Subject(), workId, like), ct);
        return result.Decision switch
        {
            LikeDecision.Done => Results.Ok(result.Like),
            LikeDecision.SignInRequired => ApiProblems.SignInRequired(),
            _ => ApiProblems.NotFound()
        };
    }
}
