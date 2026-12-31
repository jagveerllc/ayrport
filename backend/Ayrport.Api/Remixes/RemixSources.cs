using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Format;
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

/// <param name="Contents">The whole contents list of the version.</param>
/// <param name="Files">Every other file but the cover.</param>
public sealed record RemixSource(RemixGrant Grant, JsonElement Contents, IReadOnlyDictionary<string, string> Files);

/// <summary>One eligibility decision for preview, discovery, grant, review and the copy transaction.</summary>
public sealed class RemixSources(AyrportDbContext db, IOptionsMonitor<RemixOptions> options, IServiceProvider services,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, IWorkspaceDeliveryUsage usage,
    IMakers makers, FoundingCatalogOptions founding, IWorkDeliveryConfig delivery, TimeProvider clock,
    IHttpContextAccessor http, ReleaseStorage releases, Purchases? purchases = null)
{
    private const int PageSize = 24;

    /// <summary>A copy is made while the title is locked, from files that are read one by one.</summary>
    private const int MaxFiles = 100;
    private const long MaxPackage = 8 * 1024 * 1024;
    private static readonly string[] TextTypes =
        ["text/html", "text/css", "text/javascript", "text/plain", "text/markdown", "text/csv", "text/vtt", "application/json", "application/xml", "image/svg+xml"];

    /// <param name="Files">The names of the files that a copy gets.</param>
    internal sealed record Selection(RemixOffer Offer, RemixGrant? Grant, WorkReleaseRecord Release, string[]? Files = null);

    internal async Task<bool> OwnsAsync(string workspaceId, string? subject, CancellationToken ct) =>
        subject != null && await memberships.GetAsync(workspaceId, subject, ct) is { Role: WorkspaceRole.Owner } owner &&
        owner.WorkspaceId == workspaceId && owner.Subject == subject;

    /// <summary>Re-read after locking. Withdrawal, publication, moderation, retirement and pricing all change or
    /// lock this Works row. The caller holds it until the new draft and its acceptance commit together.</summary>
    public async Task<RemixSource?> ReadAsync(Guid grantId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A remix copy requires a transaction.");
        await db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM "Works" WHERE "Id" = (
                SELECT "SourceWorkId" FROM "RemixGrants" WHERE "Id" = {grantId} AND "WithdrawnAt" IS NULL
            ) FOR UPDATE
            """, ct);
        // Account erasure withdraws all of an owner's grants without changing the team titles.
        // Take the same row lock as that update, after the title lock used by manual withdrawal.
        await db.Database.ExecuteSqlAsync($"""
            SELECT 1 FROM "RemixGrants" WHERE "Id" = {grantId} AND "WithdrawnAt" IS NULL FOR UPDATE
            """, ct);
        if ((await SelectAsync(ct, grantId: grantId)).Items.SingleOrDefault() is not { Grant: { } grant, Release: var release }) return null;

        // The list has what its maker says about each file, and is never compressed. Nothing is unpacked here.
        using var package = new MemoryStream();
        await releases.CopyAsync(release.Id, ReleasePackages.Work, package, ct);
        var contents = (await AyrFile.OpenPackedAsync(package, ct: ct)).Contents;
        var files = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        try
        {
            await Parallel.ForEachAsync(await FilesAsync(release, ct), new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
                async (path, token) =>
                {
                    using var file = new MemoryStream();
                    await releases.CopyAsync(release.Id, path, file, token);
                    files[path] = Utf8.GetString(file.GetBuffer(), 0, (int)file.Length);
                });
        }
        // Its type says text and its bytes don't.
        catch (DecoderFallbackException) { return null; }
        return new(grant, contents, new SortedDictionary<string, string>(files, StringComparer.Ordinal));
    }

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private Task<string[]> FilesAsync(WorkReleaseRecord release, CancellationToken ct) => db.ReleaseFiles
        .Where(f => f.ReleaseId == release.Id && f.Sha256 != release.CoverSha256).OrderBy(f => f.Path).Select(f => f.Path).ToArrayAsync(ct);

    internal async Task<ListPage<RemixOffer>?> OffersAsync(string? cursor, CancellationToken ct)
    {
        if (WorkCursor.Parse(cursor, clock.GetUtcNow()) is not { } position) return null;
        var page = await SelectAsync(ct, cursor: position);
        return new([.. page.Items.Select(row => row.Offer)], page.NextCursor);
    }

    internal async Task<RemixOffer?> OfferAsync(Guid grantId, CancellationToken ct) =>
        (await SelectAsync(ct, grantId: grantId)).Items.SingleOrDefault()?.Offer;

    internal async Task<Selection?> PreviewAsync(string workspaceId, Guid workId, CancellationToken ct) =>
        (await SelectAsync(ct, workspaceId: workspaceId, workId: workId)).Items.SingleOrDefault() is { } found
            ? found with { Files = [WorkProject.Contents, .. await FilesAsync(found.Release, ct)] } : null;

    private async Task<ListPage<Selection>> SelectAsync(CancellationToken ct, Guid? grantId = null,
        string? workspaceId = null, Guid? workId = null, WorkCursor? cursor = null)
    {
        if (!options.CurrentValue.Enabled) return new([], null);
        var settings = WebSettings.Read(services);
        var works = settings.Catalog is { Discoverable: true, Publishable: true } && settings.ProjectsEnabled && delivery.Enabled && delivery.CanServeFiles;
        var through = cursor?.At;
        var rows = await (
            from work in db.Works.AsNoTracking()
            join release in db.WorkReleases on work.ActiveReleaseId equals release.Id
            join grant in db.RemixGrants.Where(x => x.WithdrawnAt == null) on work.Id equals grant.SourceWorkId into grants
            from grant in grants.DefaultIfEmpty()
            let files = db.ReleaseFiles.Count(f => f.ReleaseId == release.Id && f.Sha256 != release.CoverSha256)
            let texts = db.ReleaseFiles.Count(f => f.ReleaseId == release.Id && f.Sha256 != release.CoverSha256 && TextTypes.Contains(f.Type))
            let bytes = db.ReleaseFiles.Where(f => f.ReleaseId == release.Id && f.Sha256 != release.CoverSha256).Sum(f => f.Bytes)
            where (workspaceId == null ? grant != null : work.WorkspaceId == workspaceId && work.Id == workId)
                && (grantId == null || grant.Id == grantId)
                && (through == null || grant.CreatedAt <= through)
                && (grant == null || grant.ReleaseId == release.Id && grant.WorkspaceId == work.WorkspaceId &&
                    !db.DeletedAccounts.Any(a => a.Subject == grant.Grantor))
                && work.IsPublished && work.Audience == WorkAudience.Public && work.ContentAudience == ContentRating.ForEveryone
                && work.RetiredAt == null && work.HiddenAt == null && !work.CreatorSale && !work.CreatorTips && work.CreatorPrice == 0
                && !db.RemixCopies.Any(c => c.WorkId == work.Id)
                && release.IsValidated && release.InactiveSince == null && release.WorkId == work.Id
                // Only text that everybody can read already: a version that keeps what it was made from has more than that.
                && works && release.ContentsJson != null && release.SourceBytes == 0 && release.PackageBytes <= MaxPackage
                && files > 0 && files <= MaxFiles && files == texts && bytes <= WorkDrafts.MaxBytes
            orderby grant.CreatedAt descending, work.Id
            select new { work.Id, work.WorkspaceId, work.Slug, work.Title, release, grant, files })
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
                !visible.TryGetValue(ws, out var maker) || !maker.ForEveryone ||
                rights.GetValueOrDefault(ws) is not { } right || right.WorkspaceId != ws ||
                !right.IsActiveAt(clock.GetUtcNow()) || !right.HasDeliveryLeft(used.GetValueOrDefault(ws)) ||
                row.release.Contents is not { } contents || !delivery.HasFile(row.release.Id, WorkContents.Page(contents.Entry))) continue;

            string[] components = [$"All {row.files + 1} text files of this version"];
            var digest = RemixManifest.Digest(row.release, components);
            if (grant != null && (grant.TermsVersion != RemixManifest.Version || grant.Terms != RemixManifest.Terms ||
                grant.Digest != digest || !grant.Components.SequenceEqual(components) ||
                string.IsNullOrWhiteSpace(grant.Credit))) continue;
            if (!verified.Contains((ws, owner)) && !await OwnsAsync(ws, owner, ct)) continue;
            verified.Add((ws, owner));
            var credit = grant?.Credit ?? maker.Profile.Byline() ?? "";
            result.Add(new(new RemixOffer(grant?.Id, row.Id, row.release.Id, row.Title, row.Slug,
                credit, RemixManifest.Version, RemixManifest.Terms, components, digest), grant, row.release));
        }
        return new(result, next);
    }
}
