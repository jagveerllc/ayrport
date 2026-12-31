using Ayrport.Application.Delivery;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Ayrport.Infrastructure.Database;

public sealed class TitleBindings(AyrportDbContext db, IGameDeliveryConfig delivery, IMemoryCache cache) : ITitleBindings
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
            FROM "Games" g WHERE g."CreatorProduct"={product} AND g."ActiveReleaseId" IS NOT NULL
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

    private async Task<ArtifactProfile?> ProfileAsync(Guid id, Guid release, CancellationToken ct)
    {
        var json = await db.GameReleases.AsNoTracking()
            .Where(r => r.Id == release && r.GameId == id && r.IsValidated)
            .Select(r => r.ArtifactJson).SingleOrDefaultAsync(ct);
        try { return ArtifactProfile.Read(json); }
        catch (PackageRejectedException) { return null; }
    }

    // Only a proposal for review in Accounts. The storage kind and presentation action alone
    // cannot identify the product. An operator must approve this exact immutable version.
    public static string? ProposedType(ArtifactProfile profile)
    {
        string? selected = null;
        foreach (var category in profile.Categories)
        {
            var candidate = category switch
            {
                "game" or "games" => PublicationKinds.Game,
                "story" or "stories" or "book" or "fiction" => PublicationKinds.Story,
                "poem" or "poetry" => PublicationKinds.Poem,
                "music" or "track" or "audio" or "song" => PublicationKinds.Track,
                "graphic" or "graphics" or "gallery" or "image" or "illustration" => PublicationKinds.Image,
                "video" or "film" or "movie" or "animation" => "unsupported",
                _ => null
            };
            if (candidate is null) continue;
            if (candidate == "unsupported" || selected != null && selected != candidate) return null;
            selected = candidate;
        }
        return profile.Action switch
        {
            "explore" => selected,
            "play" when selected == PublicationKinds.Game => selected,
            "read" when selected is PublicationKinds.Poem or PublicationKinds.Story => selected,
            "listen" when selected == PublicationKinds.Track => selected,
            "view" when selected == PublicationKinds.Image => selected,
            _ => null
        };
    }

    public async Task<string?> CommercialTypeAsync(Guid id, Guid release, CancellationToken ct) =>
        await ProfileAsync(id, release, ct) is { } profile ? ProposedType(profile) : null;

    public async Task<string?> SampleIssueAsync(Guid id, Guid release, string kind, bool live, CancellationToken ct)
    {
        if (kind != PublicationKinds.Game || await ProfileAsync(id, release, ct) is not { } profile)
            return "Choose a validated multimedia release of this title.";
        if (ProposedType(profile) is null) return ITitleBindings.ClassificationIssue;
        return await ArtifactSalePolicy.IssueAsync(db, delivery, id, release, profile, live, ct, cache);
    }
}
