using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Discussion;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.RateLimits;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

public static class DiscussionEndpoints
{
    public static IServiceCollection AddDiscussion(this IServiceCollection services)
    {
        services.AddScoped<DiscussionStore>();
        services.AddScoped<IDiscussionStats>(s => s.GetRequiredService<DiscussionStore>());
        services.AddScoped<IDiscussionStore>(s => s.GetRequiredService<DiscussionStore>());
        return services;
    }

    public sealed record CreateBody(string? Text, Guid? ClientRequestId, Guid? ReplyToId, bool Spoiler = false);
    public sealed record VisibilityBody(bool? Hidden);
    public sealed record SettingsBody(bool? Enabled);

    public static void MapDiscussionEndpoints(this WebApplication app)
    {
        // Only for people: no key, assistant or work may write here.
        var group = app.MapGroup("/api/works/{workId:guid}/comments");
        group.MapGet("", (Guid workId, int? limit, string? cursor, HttpContext http, ISender sender, CancellationToken ct) =>
            List(http, sender, workId, null, limit, cursor, ct)).LimitCatalog();
        group.MapGet("/{rootId:guid}/replies", (Guid workId, Guid rootId, int? limit, string? cursor,
            HttpContext http, ISender sender, CancellationToken ct) =>
            List(http, sender, workId, rootId, limit, cursor, ct)).LimitCatalog();

        group.MapPost("", (Guid workId, CreateBody? body, HttpContext http, ISender sender, CancellationToken ct) =>
            Write(http, sender, workId, new PostComment(body?.ClientRequestId, body?.Text, body?.ReplyToId, body?.Spoiler == true), ct))
            .RequireAuthorization().Limit("discussion-post", 15).WithMetadata(new RequestSizeLimitAttribute(8192));

        group.MapDelete("/{id:guid}", (Guid workId, Guid id, HttpContext http, ISender sender, CancellationToken ct) =>
            Write(http, sender, workId, new WithdrawComment(id), ct))
            .RequireAuthorization().LimitPlayerData();
        group.MapPut("/{id:guid}/like", (Guid workId, Guid id, HttpContext http, ISender sender, CancellationToken ct) =>
            Write(http, sender, workId, new LikeComment(id, true), ct))
            .RequireAuthorization().LimitLikes();
        group.MapDelete("/{id:guid}/like", (Guid workId, Guid id, HttpContext http, ISender sender, CancellationToken ct) =>
            Write(http, sender, workId, new LikeComment(id, false), ct))
            .RequireAuthorization().LimitLikes();
        group.MapPut("/{id:guid}/visibility", (Guid workId, Guid id, VisibilityBody? body, HttpContext http,
            ISender sender, CancellationToken ct) => Write(http, sender, workId, new HideComment(id, body?.Hidden), ct))
            .RequireAuthorization().LimitPlayerData();
        group.MapPut("/settings", (Guid workId, SettingsBody? body, HttpContext http, ISender sender,
            CancellationToken ct) => Write(http, sender, workId, new EnableDiscussion(body?.Enabled), ct))
            .RequireAuthorization().LimitPlayerData();
    }

    private static async Task<IResult> List(HttpContext http, ISender sender, Guid work, Guid? root, int? limit,
        string? cursor, CancellationToken ct) =>
        Answer(await sender.Send(new ReadCommentsQuery(work, http.User.Subject(), root, cursor, limit ?? 20), ct));

    private static async Task<IResult> Write(HttpContext http, ISender sender, Guid work, CommentAction action,
        CancellationToken ct) =>
        Answer(await sender.Send(new ChangeDiscussionCommand(work, http.User.Subject(), action), ct));

    private static IResult Answer(DiscussionResult result) => result.Outcome switch
    {
        DiscussionOutcome.Ok => result.Value == null ? Results.NoContent() : Results.Ok(result.Value),
        DiscussionOutcome.Created => Results.Json(result.Value, statusCode: 201),
        DiscussionOutcome.Invalid => ApiProblems.Invalid("Check the comment's text and identifiers."),
        DiscussionOutcome.Unauthorized => ApiProblems.SignInRequired(),
        DiscussionOutcome.Disabled => ApiProblems.Problem(409, "discussion-disabled",
            "The publisher has turned comments off."),
        DiscussionOutcome.Conflict => ApiProblems.Problem(409, "comment-conflict",
            "Duplicate comment or conflicting request."),
        DiscussionOutcome.Throttled => ApiProblems.Problem(429, "comment-limit",
            "Please wait before posting another comment."),
        _ => ApiProblems.NotFound()
    };
}
