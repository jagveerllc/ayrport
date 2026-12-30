using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Remixes;

public sealed class RemixOptions
{
    public bool Enabled { get; set; }
}

public sealed record RemixSource(RemixGrant Grant, string Title, string Content);

/// <summary>One eligibility decision for preview, discovery, grant, review and the copy transaction.</summary>
public sealed class RemixSources(AyrportDbContext db, IOptionsMonitor<RemixOptions> options, IServiceProvider services,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, IWorkspaceDeliveryUsage usage,
    IMakers makers, FoundingCatalogOptions founding, IGameDeliveryConfig delivery, TimeProvider clock,
    IHttpContextAccessor http, Purchases? purchases = null)
{
    private const int PageSize = 24;

    internal sealed record Selection(RemixOffer Offer, RemixGrant? Grant, string Content);

    internal async Task<bool> OwnsAsync(string workspaceId, string? subject, CancellationToken ct) =>
        subject != null && await memberships.GetAsync(workspaceId, subject, ct) is { Role: WorkspaceRole.Owner } owner &&
        owner.WorkspaceId == workspaceId && owner.Subject == subject;

    /// <summary>Re-read after locking. Withdrawal, publication, moderation, retirement and pricing all change or
    /// lock this Games row. The caller holds it until the new draft and its acceptance commit together.</summary>
    public async Task<RemixSource?> ReadAsync(Guid grantId, bool forUpdate, CancellationToken ct)
    {
        if (forUpdate)
        {
            if (db.Database.CurrentTransaction is null)
                throw new InvalidOperationException("A remix copy requires a transaction.");
            await db.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM "Games" WHERE "Id" = (
                    SELECT "SourceGameId" FROM "RemixGrants" WHERE "Id" = {grantId} AND "WithdrawnAt" IS NULL
                ) FOR UPDATE
                """, ct);
            // Account erasure withdraws all of an owner's grants without changing the team titles.
            // Take the same row lock as that update, after the title lock used by manual withdrawal.
            await db.Database.ExecuteSqlAsync($"""
                SELECT 1 FROM "RemixGrants" WHERE "Id" = {grantId} AND "WithdrawnAt" IS NULL FOR UPDATE
                """, ct);
        }
        var found = (await SelectAsync(ct, grantId: grantId)).Items.SingleOrDefault();
        return found?.Grant is { } grant ? new(grant, found.Offer.Title, found.Content) : null;
    }

    internal async Task<ListPage<RemixOffer>?> OffersAsync(string? cursor, CancellationToken ct)
    {
        if (WorkCursor.Parse(cursor, clock.GetUtcNow()) is not { } position) return null;
        var page = await SelectAsync(ct, cursor: position);
        return new([.. page.Items.Select(row => row.Offer)], page.NextCursor);
    }

    internal async Task<RemixOffer?> OfferAsync(Guid grantId, CancellationToken ct) =>
        (await SelectAsync(ct, grantId: grantId)).Items.SingleOrDefault()?.Offer;

    internal async Task<Selection?> PreviewAsync(string workspaceId, Guid gameId, CancellationToken ct) =>
        (await SelectAsync(ct, workspaceId: workspaceId, gameId: gameId)).Items.SingleOrDefault();

    private async Task<ListPage<Selection>> SelectAsync(CancellationToken ct, Guid? grantId = null,
        string? workspaceId = null, Guid? gameId = null, WorkCursor? cursor = null)
    {
        if (!options.CurrentValue.Enabled) return new([], null);
        var settings = WebSettings.Read(services);
        var kinds = settings.Catalog.Discoverable.Intersect(settings.Catalog.Publishable).ToArray();
        var games = settings.ProjectsEnabled && delivery.Enabled && delivery.CanServeFiles;
        var through = cursor?.At;
        var rows = await (
            from game in db.Games.AsNoTracking()
            join release in db.GameReleases on game.ActiveReleaseId equals release.Id
            join grant in db.RemixGrants.Where(x => x.WithdrawnAt == null) on game.Id equals grant.SourceGameId into grants
            from grant in grants.DefaultIfEmpty()
            join source in db.ProjectSources on release.Id equals source.ReleaseId into projects
            from source in projects.DefaultIfEmpty()
            where (workspaceId == null ? grant != null : game.WorkspaceId == workspaceId && game.Id == gameId)
                && (grantId == null || grant.Id == grantId)
                && (through == null || grant.CreatedAt <= through)
                && (grant == null || grant.ReleaseId == release.Id && grant.WorkspaceId == game.WorkspaceId &&
                    grant.Kind == game.Kind && !db.DeletedAccounts.Any(a => a.Subject == grant.Grantor))
                && game.IsPublished && game.Audience == GameAudience.Public && game.LiveSuitability == ContentRating.General
                && game.RetiredAt == null && game.HiddenAt == null && !game.CreatorSale && !game.CreatorTips && game.CreatorPrice == 0
                && !db.RemixCopies.Any(c => c.GameId == game.Id) && kinds.Contains(game.Kind)
                && release.IsValidated && release.InactiveSince == null && release.GameId == game.Id
                && (game.Kind == PublicationKinds.Poem || games && game.Kind == PublicationKinds.Game && source != null &&
                    !db.ProjectSourceFiles.Any(f => f.SourceId == source.Id) &&
                    db.ReleaseFiles.Any(f => f.ReleaseId == release.Id && f.Path == "index.html" && f.Bytes > 0))
            orderby grant.CreatedAt descending, game.Id
            select new { game.Id, game.Kind, game.WorkspaceId, game.Slug, game.LiveTitle, game.LiveWork, release, grant, source,
                files = db.ReleaseFiles.Where(file => file.ReleaseId == release.Id).Take(8)
                    .Select(file => new ProcessedFile(file.Path, file.Bytes, file.Sha256)).ToArray() })
            .AsNoTracking().Skip((cursor?.Page ?? 0) * PageSize).Take(PageSize + 1).ToListAsync(ct);
        if (rows.Count == 0) return new([], null);

        // Advance over candidates even if every offer fails the live checks below. The cursor
        // contains only the page and request time, never the identity of a hidden source.
        string? next = null;
        if (rows.Count > PageSize)
        {
            rows.RemoveAt(PageSize);
            next = cursor?.Next();
        }

        // No purchase, operator bypass, private preview or team download allowance confers permission.
        var viewer = http.HttpContext?.User.Subject();
        var workspaces = rows.Select(r => r.WorkspaceId).Distinct().ToArray();
        var visible = await makers.FindAsync(workspaces, viewer, ct);
        var rights = await entitlements.GetManyAsync(workspaces, ct);
        var used = await usage.GetManyAsync(workspaces, ct);
        List<Selection> result = [];
        HashSet<(string Workspace, string Owner)> verified = [];
        foreach (var row in rows)
        {
            var ws = row.WorkspaceId;
            var grant = row.grant;
            var owner = grant?.Grantor ?? viewer;
            if (owner == null || !founding.Allows(owner, ws) || purchases.Sells(row.Id) ||
                !PublicationKinds.Valid(row.Kind, row.LiveWork) ||
                !visible.TryGetValue(ws, out var maker) || !maker.ForEveryone ||
                rights.GetValueOrDefault(ws) is not { } right || right.WorkspaceId != ws ||
                !right.IsActiveAt(clock.GetUtcNow()) || !right.HasDeliveryLeft(used.GetValueOrDefault(ws)) ||
                row.Kind == PublicationKinds.Game && !delivery.HasFile(row.release.Id, "index.html") ||
                RemixManifest.From(row.Kind, row.release, row.source, row.files) is not { } manifest) continue;

            var digest = manifest.Digest(row.Kind, row.release);
            if (grant != null && (grant.TermsVersion != RemixManifest.Version || grant.Terms != RemixManifest.Terms ||
                grant.Digest != digest || !grant.Components.SequenceEqual(manifest.Components) ||
                string.IsNullOrWhiteSpace(grant.Credit))) continue;
            if (!verified.Contains((ws, owner)) && !await OwnsAsync(ws, owner, ct)) continue;
            verified.Add((ws, owner));
            var credit = grant?.Credit ?? row.LiveWork?.Author ?? maker.Profile.Byline() ?? "";
            result.Add(new(new RemixOffer(grant?.Id, row.Id, row.release.Id, row.Kind, row.LiveTitle, row.Slug,
                credit, RemixManifest.Version, RemixManifest.Terms, manifest.Components, digest), grant, manifest.Content));
        }
        return new(result, next);
    }
}
