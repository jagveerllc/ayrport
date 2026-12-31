using Ayrport.Application.Delivery;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Ayrport.Infrastructure.Database;

public sealed class TitleBindings(AyrportDbContext db, IWorkDeliveryConfig delivery, IMemoryCache cache) : ITitleBindings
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

    public Task WithdrawDisabledAsync(string product, bool unavailable, CancellationToken ct)
    {
        if (!unavailable) return Task.CompletedTask;
        // Enqueue once at startup. Existing outbox receipts survive a restart or a failed Accounts call.
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "CreatorWithdrawals" ("Product", "Title", "Release")
            SELECT g."CreatorProduct",g."Id",g."ActiveReleaseId"
            FROM "Works" g WHERE g."CreatorProduct"={product} AND g."ActiveReleaseId" IS NOT NULL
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
                g."CreatorSale" AS "Sale",g."CreatorTips" AS "Tips",g."WorkspaceId",
                EXISTS (SELECT FROM "CreatorWithdrawals" WHERE "Title"=g."Id") AS "Pending"
            FROM "Works" g WHERE g."Id"=ANY({ids}) AND (g."CreatorSale" OR g."CreatorTips")
            """).ToDictionaryAsync(g => g.Id, ct);

    public async Task<TitleOffering?> OfferingAsync(Guid id, Guid release, CancellationToken ct) =>
        (await db.WorkReleases.AsNoTracking().SingleOrDefaultAsync(r => r.Id == release && r.WorkId == id && r.IsValidated, ct))
            ?.Contents is { } contents && contents.CommercialType() is { } type
            ? new(type, contents.Title, contents.Content.IsMature) : null;

    public async Task<string?> SampleIssueAsync(Guid id, Guid release, bool live, CancellationToken ct, bool opening = false) =>
        (await SalePolicy.IssuesAsync(db, delivery, [(id, release)], live, ct, cache, opening))[release];

    public Task<IReadOnlySet<Guid>> WithFreePreviewsAsync(IReadOnlyCollection<Guid> releases, CancellationToken ct) =>
        SalePolicy.WithFreePreviewsAsync(db, delivery, releases, cache, ct);

    public async Task<IReadOnlySet<Guid>> SellableAsync(IEnumerable<TitleBinding> titles, CancellationToken ct)
    {
        var versions = titles.Where(t => t.Version is not null).ToDictionary(t => t.Id, t => t.Version!.Value);
        var issues = await SalePolicy.IssuesAsync(db, delivery, [.. versions.Select(v => (v.Key, v.Value))], live: true, ct, cache);
        return versions.Where(v => issues[v.Value] is null).Select(v => v.Key).ToHashSet();
    }
}
