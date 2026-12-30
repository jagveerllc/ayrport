using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Startup;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Remixes;

/// <summary>New copies pass through normal title creation, including memberships, capacity,
/// idempotency and slug allocation. AcceptAsync and inserting the title share one transaction.</summary>
internal sealed class RemixAdmission(RemixSources sources, IOptionsMonitor<RemixOptions> options,
    TimeProvider clock) : IRemixAdmission
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Acceptance(Guid GrantId, Guid RequestId, string Digest, string TermsVersion,
        bool Accepted, string Title, string? Slug = null);

    public static void Map(WebApplication app) =>
        app.MapPost("/api/workspaces/{workspaceId}/remixes", CreateAsync)
            .WithMetadata(new RequestSizeLimitAttribute(8192)).RequireAuthorization().LimitTitleChanges();

    private static async Task<IResult> CreateAsync(HttpContext http, string workspaceId, Acceptance? body,
        ISender sender, AyrportDbContext db, IOptionsMonitor<RemixOptions> settings, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (!settings.CurrentValue.Enabled || http.User.IsKey() || http.User.AgentId() != null ||
            http.User.Subject() is not { } subject) return ApiProblems.NotFound();
        if (body is not { Accepted: true, Digest.Length: 64, TermsVersion.Length: > 0 and <= 100 } ||
            body.RequestId == Guid.Empty || body.GrantId == Guid.Empty)
            return ApiProblems.Invalid("Review the release and accept the current terms.");

        // This lookup determines routing only. A retry after withdrawal can still find the recipient's
        // existing title. The receipt and current workspace access are checked under the quota lock.
        var kind = await db.RemixGrants.Where(g => g.Id == body.GrantId).Select(g => g.Kind)
            .SingleOrDefaultAsync(ct) ?? await (
                from copy in db.RemixCopies
                join game in db.Games on copy.GameId equals game.Id
                where copy.WorkspaceId == workspaceId && copy.Recipient == subject &&
                      copy.RequestId == body.RequestId && copy.GrantId == body.GrantId
                select game.Kind).SingleOrDefaultAsync(ct);
        if (kind == null) return ApiProblems.NotFound();

        var claim = new RemixClaim(body.GrantId, body.RequestId, subject, body.TermsVersion, body.Digest);
        var result = await sender.Send(new CreateGameCommand(subject, workspaceId, body.Slug,
            body.Title ?? "", "", kind, RequestId: body.RequestId, Remix: claim), ct);
        return GameEndpoints.CreationResponse(workspaceId, result);
    }

    public async Task<ApprovedRemix?> AcceptAsync(GameDraft draft, RemixClaim claim, CancellationToken ct)
    {
        if (!options.CurrentValue.Enabled || await sources.ReadAsync(claim.GrantId, true, ct) is not { } source)
            return null;
        var grant = source.Grant;
        if (grant.TermsVersion != claim.TermsVersion || grant.Digest != claim.Digest ||
            grant.Kind != draft.Kind || grant.WithdrawnAt != null || Encoding.UTF8.GetByteCount(source.Content) > WorkDrafts.MaxBytes)
            return null;
        using var json = JsonDocument.Parse(source.Content);
        var valid = draft.Kind switch
        {
            PublicationKinds.Poem => StarterContent.Valid(draft.Kind, json.RootElement),
            PublicationKinds.Game => GameProject.Buildable(json.RootElement),
            _ => false
        };
        if (!valid || !options.CurrentValue.Enabled) return null;
        var copy = new RemixCopy
        {
            GameId = draft.Id, WorkspaceId = draft.WorkspaceId, Recipient = claim.Recipient,
            RequestId = claim.RequestId, GrantId = grant.Id, Grantor = grant.Grantor,
            SourceGameId = grant.SourceGameId, ReleaseId = grant.ReleaseId, Credit = grant.Credit,
            Digest = grant.Digest, TermsVersion = grant.TermsVersion, Terms = grant.Terms,
            Components = [.. grant.Components], CreatedAt = clock.GetUtcNow()
        };
        return new(copy, source.Content);
    }
}
