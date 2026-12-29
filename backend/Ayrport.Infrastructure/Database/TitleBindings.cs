using Ayrport.Application.Delivery;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class TitleBindings(AyrportDbContext db, StoryOptions stories, IGameDeliveryConfig delivery) : ITitleBindings
{
    public async Task<IReadOnlyList<ListingWithdrawal>> ClaimAsync(string product, Guid? id, CancellationToken ct) =>
        await db.Database.SqlQuery<ListingWithdrawal>($"""
            UPDATE "CreatorWithdrawals" SET "Ready" = now() + interval '90 seconds'
            WHERE "Id" IN (
                SELECT "Id" FROM "CreatorWithdrawals"
                WHERE "Product" = {product} AND ("Title" = {id.GetValueOrDefault()} OR {id == null})
                  AND "Ready" <= now()
                ORDER BY "Ready" LIMIT 8 FOR UPDATE SKIP LOCKED
            )
            RETURNING "Id", "Title", "Release"
            """).ToListAsync(ct);

    private bool OffersExcerpts => stories.Reading && stories.Discovery && stories.Excerpts;

    public Task WithdrawDisabledAsync(string product, bool unavailable, CancellationToken ct)
    {
        if (!unavailable && OffersExcerpts) return Task.CompletedTask;
        // Enqueue once at startup. Existing outbox receipts survive a restart or a failed Accounts call.
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "CreatorWithdrawals" ("Product", "Title", "Release")
            SELECT g."CreatorProduct",g."Id",g."ActiveReleaseId"
            FROM "Games" g WHERE g."CreatorProduct"={product} AND g."ActiveReleaseId" IS NOT NULL
              AND ({unavailable} OR (g."Kind"='story' AND g."CreatorSale"))
              AND g."IsPublished" AND g."RetiredAt" IS NULL AND g."HiddenAt" IS NULL
              AND NOT EXISTS (SELECT FROM "CreatorWithdrawals" w WHERE w."Title"=g."Id"
                AND w."Product"=g."CreatorProduct" AND w."Release"=g."ActiveReleaseId")
            """, ct);
    }

    public Task ConfirmAsync(Guid receipt, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"""DELETE FROM "CreatorWithdrawals" WHERE "Id" = {receipt}""", ct);

    public Task<bool> WaitingAsync(Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM "CreatorWithdrawals" WHERE "Title" = {id}) AS "Value"
            """).SingleAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, TitleBinding>> FindAsync(Guid[] ids, CancellationToken ct) =>
        await db.Database.SqlQuery<TitleBinding>($"""
            SELECT g."Id",g."ActiveReleaseId" AS "Version",g."CreatorProduct" AS "Product",
                g."CreatorSale" AS "Sale",g."CreatorTips" AS "Tips",g."Kind",g."WorkspaceId",
                EXISTS (SELECT FROM "CreatorWithdrawals" WHERE "Title"=g."Id") AS "Pending"
            FROM "Games" g WHERE g."Id"=ANY({ids}) AND (g."CreatorSale" OR g."CreatorTips")
            """).ToDictionaryAsync(g => g.Id, ct);

    public async Task<bool> BindAsync(IEditableGame title, string product, bool sale, CancellationToken ct)
    {
        // The update takes the same row lock as GameletStudioStore. A concurrent final excerpt
        // removal either commits first and fails this check, or sees the binding and queues withdrawal.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var count = await db.Games.Where(g => g.Id == title.Id && g.WorkspaceId == title.WorkspaceId &&
                g.ActiveReleaseId == title.ActiveReleaseId && g.MetadataRevision == title.MetadataRevision &&
                g.Title == title.Title && (!g.IsPublished || g.LiveTitle == title.Title) && g.HiddenAt == null && g.RetiredAt == null &&
                g.Audience == GameAudience.Public && g.IsPublished == title.IsPublished &&
                (g.CreatorProduct == null || g.CreatorProduct == product))
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.CreatorProduct, product)
                .SetProperty(g => g.CreatorSale, g => sale || g.CreatorSale)
                .SetProperty(g => g.CreatorTips, g => !sale || g.CreatorTips), ct);
        if (count != 1) return false;
        if (sale && title.Kind == PublicationKinds.Story && title.IsPublished &&
            (!OffersExcerpts || title.ActiveReleaseId is not { } release || !await HasExcerptAsync(db, title.Id, release, ct)))
            return false;
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<string?> SampleIssueAsync(Guid id, Guid release, string kind, bool live, CancellationToken ct)
    {
        if (PublicationKinds.IsNative(kind))
        {
            var json = await db.GameReleases.AsNoTracking().Where(r => r.Id == release && r.GameId == id && r.IsValidated)
                .Select(r => r.NativeJson).SingleOrDefaultAsync(ct);
            return NativeEdition.Read(json) is { } edition ? edition.SaleIssue(kind) : "Choose a validated edition.";
        }
        var story = kind == PublicationKinds.Story;
        var slugs = await db.Set<ReleaseGameletRecord>().AsNoTracking().Where(r => r.ReleaseId == release)
            .Select(r => r.Slug).ToListAsync(ct);
        if (story && (!OffersExcerpts || slugs.Count == 0))
            return "Declare a story excerpt and enable excerpts on this instance.";
        if (slugs.Count > 0)
        {
            var indexes = slugs.Select(slug => PaidTitles.SampleRoot(story, slug) + "index.html").ToArray();
            var found = await db.ReleaseFiles.Where(f => f.ReleaseId == release && indexes.Contains(f.Path) && f.Bytes > 0)
                .Select(f => f.Path).ToListAsync(ct);
            if (indexes.FirstOrDefault(i => !found.Contains(i) || !delivery.HasFile(release, i)) is { } index)
                return $"Include {index} and all the files for this free sample in its own folder.";
        }
        if (story && live && !await HasExcerptAsync(db, id, release, ct))
            return "Publish a free excerpt of this release first.";
        return null;
    }

    internal static Task<bool> HasExcerptAsync(AyrportDbContext db, Guid id, Guid release, CancellationToken ct) =>
        (from t in db.Gamelets
            join r in db.GameletRevisions on t.ActiveRevisionId equals r.Id
            join g in db.Games on t.GameId equals g.Id
            where t.GameId == id && g.ActiveReleaseId == release && t.RetiredAt == null && r.GameletId == t.Id && r.ReleaseId == release &&
                db.Set<ReleaseGameletRecord>().Any(d => d.ReleaseId == release && d.Slug == t.Slug && d.Sha256 == r.Sha256 &&
                    d.RouteId != null && (d.Suitability == ContentRating.General || g.LiveSuitability != ContentRating.General))
            select t.Id).AnyAsync(ct);
}
