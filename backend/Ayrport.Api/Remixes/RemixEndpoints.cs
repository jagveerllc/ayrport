using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Startup;
using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Remixes;

public static class RemixEndpoints
{
    public static void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RemixOptions>().Bind(configuration.GetSection("Remixes"));
        services.AddScoped<RemixSources>();
    }

    public static void Map(WebApplication app)
    {
        var routes = app.MapGroup("/api");
        routes.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "private, no-store";
            if (http.User.IsKey() || http.User.AgentId() != null) return ApiProblems.NotFound();
            return await next(context);
        });
        routes.MapGet("/remixes", async (string? cursor, HttpContext http, RemixSources sources, CancellationToken ct) =>
        {
            if (await sources.OffersAsync(cursor, ct) is not { } page)
                return ApiProblems.Invalid("Use a cursor from an earlier page.");
            if (page.NextCursor is { } next) http.Response.Headers["X-Ayrport-Next-Cursor"] = next;
            return Results.Ok(page.Items);
        }).LimitCatalog();
        routes.MapGet("/remixes/{grantId:guid}", async (Guid grantId, RemixSources sources, CancellationToken ct) =>
            await sources.OfferAsync(grantId, ct) is { } offer
                ? Results.Ok(offer) : ApiProblems.NotFound()).LimitCatalog();

        var owner = routes.MapGroup("/workspaces/{workspaceId}/games/{gameId:guid}/remix").RequireAuthorization();
        owner.MapGet("", PreviewAsync).LimitEdits();
        owner.MapPost("", ApproveAsync).WithMetadata(new RequestSizeLimitAttribute(8192)).LimitTitleChanges();
        owner.MapDelete("", WithdrawAsync).LimitTitleChanges();
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Approval(Guid ReleaseId, string Digest, string TermsVersion, string Terms,
        string Credit, bool RightsConfirmed);

    private static IResult Status(Guid? activeGrantId, RemixSources.Selection? selection)
    {
        string? sourcePreview = selection?.Content;
        if (selection?.Offer.Kind == PublicationKinds.Poem)
            sourcePreview = JsonSerializer.Deserialize<JsonElement>(selection.Content)
                .GetProperty("edition").GetProperty("text").GetString();
        return Results.Ok(new { activeGrantId, offer = selection?.Offer, sourcePreview });
    }

    private static async Task<IResult> PreviewAsync(string workspaceId, Guid gameId, HttpContext http,
        RemixSources sources, AyrportDbContext db, CancellationToken ct)
    {
        if (!await sources.OwnsAsync(workspaceId, http.User.Subject(), ct) ||
            !await db.Games.AnyAsync(g => g.Id == gameId && g.WorkspaceId == workspaceId && g.RetiredAt == null, ct))
            return ApiProblems.NotFound();
        var active = await db.RemixGrants.Where(g => g.SourceGameId == gameId && g.WithdrawnAt == null)
            .Select(g => (Guid?)g.Id).SingleOrDefaultAsync(ct);
        return Status(active, await sources.PreviewAsync(workspaceId, gameId, ct));
    }

    private static async Task<IResult> ApproveAsync(string workspaceId, Guid gameId, Approval body, HttpContext http,
        RemixSources sources, AyrportDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (http.User.Subject() is not { } actor || !await sources.OwnsAsync(workspaceId, actor, ct))
            return ApiProblems.NotFound();
        if (!body.RightsConfirmed || body.Credit is not { Length: > 0 and <= 120 } credit ||
            credit != credit.Trim() || credit.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029') ||
            !credit.EnumerateRunes().Any(Rune.IsLetterOrDigit))
            return ApiProblems.Invalid("Confirm rights to every component and enter the author credit on one line, up to 120 characters.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await RemixGrant.LockGrantorAsync(db, actor, ct);
        if (await db.DeletedAccounts.AnyAsync(a => a.Subject == actor, ct)) return ApiProblems.NotFound();
        await LockAsync(db, workspaceId, gameId, ct);
        if (await sources.PreviewAsync(workspaceId, gameId, ct) is not { } selection)
            return ApiProblems.NotFound();
        var offer = selection.Offer;
        if (body.ReleaseId != offer.ReleaseId || body.Digest != offer.Digest || body.TermsVersion != offer.TermsVersion ||
            body.Terms != offer.Terms || selection.Grant != null)
            return ApiProblems.Problem(409, "remix-changed", "Review the current release and terms before sharing.");

        var grant = new RemixGrant
        {
            Id = Guid.NewGuid(), Grantor = actor, WorkspaceId = workspaceId, SourceGameId = gameId,
            ReleaseId = offer.ReleaseId, Kind = offer.Kind, Credit = credit, TermsVersion = offer.TermsVersion,
            Terms = offer.Terms, Digest = offer.Digest, Components = offer.Components, CreatedAt = clock.GetUtcNow()
        };
        db.RemixGrants.Add(grant);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Status(grant.Id, selection with { Offer = offer with { GrantId = grant.Id, Credit = credit } });
    }

    // Withdrawal remains possible when publishing, remix or the original release has been disabled.
    private static async Task<IResult> WithdrawAsync(string workspaceId, Guid gameId, Guid grantId, HttpContext http,
        RemixSources sources, AyrportDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var subject = http.User.Subject();
        if (!await sources.OwnsAsync(workspaceId, subject, ct)) return ApiProblems.NotFound();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, workspaceId, gameId, ct);
        var grant = await db.RemixGrants.SingleOrDefaultAsync(g => g.Id == grantId && g.SourceGameId == gameId &&
            g.WorkspaceId == workspaceId, ct);
        if (grant == null || !await sources.OwnsAsync(workspaceId, subject, ct)) return ApiProblems.NotFound();
        // Any authorized copy carries its own evidence. The withdrawal receipt no longer needs personal details.
        grant.WithdrawnAt ??= clock.GetUtcNow();
        grant.Credit = grant.Grantor = "";
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static Task LockAsync(AyrportDbContext db, string workspaceId, Guid gameId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM "Games" WHERE "Id" = {gameId} AND "WorkspaceId" = {workspaceId} FOR UPDATE
            """, ct);
}
