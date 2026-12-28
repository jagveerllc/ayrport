using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Accounts;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ayrport.Infrastructure.Works;

public sealed class CollectionStore(AyrportDbContext db, ProfileDirectory people) : ICollectionStore
{
    /// <summary>
    /// The collections the viewer may see: their own, public ones and, opened by its address
    /// (<paramref name="byAddress"/>), an unlisted one.
    /// </summary>
    /// <param name="seen">Whom the viewer sees.</param>
    internal static IQueryable<ExhibitionRecord> Visible(AyrportDbContext db, string? viewer, IQueryable<Profile> seen,
        bool byAddress) =>
        db.Set<ExhibitionRecord>().AsNoTracking().Where(c => c.Owner == viewer ||
            (c.Visibility == CollectionVisibility.Public ||
                byAddress && c.Visibility == CollectionVisibility.Unlisted) &&
            c.HiddenAt == null && seen.Any(p => p.Sub == c.Owner) &&
            !db.DeletedAccounts.Any(a => a.Subject == c.Owner));

    public async Task<IReadOnlyList<CollectionSummary>> ListAsync(string? viewer, string? maker, int take,
        CancellationToken ct = default)
    {
        var seen = await people.SeenByAsync(viewer, ct);
        var found = Visible(db, viewer, seen, byAddress: false);
        if (maker is not null)
            found = found.Where(c => c.Visibility == CollectionVisibility.Public && c.HiddenAt == null &&
                seen.Any(p => p.Id == maker && p.Sub == c.Owner));
        return [.. (await With(found.OrderByDescending(c => c.Owner == viewer).ThenByDescending(c => c.UpdatedAt).Take(take))
                .ToListAsync(ct)).OrderByDescending(x => x.Row.Owner == viewer).ThenByDescending(x => x.Row.UpdatedAt)
            .Select(x => new CollectionSummary(x.Row.Id, x.Row.Title, x.Row.Introduction, x.Row.Visibility,
                x.Row.Owner == viewer, x.Hidden, x.Row.Visibility == CollectionVisibility.Public ? x.Maker?.Summary() : null))];
    }

    private sealed class Made
    {
        public required ExhibitionRecord Row { get; init; }
        public Profile? Maker { get; init; }
        public bool Hidden => Row.HiddenAt is not null || Maker?.Hidden == true;
    }

    private IQueryable<Made> With(IQueryable<ExhibitionRecord> collections) =>
        from c in collections
        join p in db.Set<Profile>() on c.Owner equals p.Sub into makers
        from maker in makers.DefaultIfEmpty()
        select new Made { Row = c, Maker = maker };

    public async Task<IReadOnlyList<CollectionPage>> ListPublicAsync(int most, CancellationToken ct = default) =>
        await Visible(db, viewer: null, people.VisibleTo(null), byAddress: false).OrderByDescending(c => c.UpdatedAt).Take(most)
            .Select(c => new CollectionPage(c.Id, c.UpdatedAt)).ToArrayAsync(ct);

    public async Task<StoredCollection?> FindVisibleAsync(Guid id, string? viewer, CancellationToken ct = default)
    {
        var seen = await people.SeenByAsync(viewer, ct);
        var found = await With(Visible(db, viewer, seen, byAddress: true).Where(c => c.Id == id)).SingleOrDefaultAsync(ct);
        return found?.Row is { } row
            ? new StoredCollection(row.Id, row.Owner, row.Title, row.Introduction, row.Visibility, row.Revision,
                row.CoverId, Entries(row.ItemsJson), found.Hidden, found.Maker?.Summary())
            : null;
    }

    public Task<OwnCollection?> FindOwnAsync(Guid id, string owner, CancellationToken ct = default) =>
        Own(id, owner).Select(c => new OwnCollection(c.Revision, c.Visibility)).SingleOrDefaultAsync(ct);

    public async Task<CollectionResult> SaveAsync(StoredCollection collection, int most, DateTimeOffset at,
        CancellationToken ct = default)
    {
        var items = JsonSerializer.Serialize(collection.Entries);
        var next = collection.Revision + 1;
        var saved = new CollectionResult(CollectionOutcome.Ok, new CollectionSaved(collection.Id, next));
        if (collection.Revision != 0)
            return await Own(collection.Id, collection.Owner).Where(c => c.Revision == collection.Revision)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.Title, collection.Title)
                    .SetProperty(c => c.Introduction, collection.Introduction)
                    .SetProperty(c => c.Visibility, collection.Visibility)
                    .SetProperty(c => c.ItemsJson, items)
                    .SetProperty(c => c.CoverId, collection.CoverId)
                    .SetProperty(c => c.UpdatedAt, at)
                    .SetProperty(c => c.Revision, next), ct) == 1 ? saved : CollectionOutcome.Conflict;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await GameServiceLocks.TakeAsync(db, GameServiceLocks.Collections(collection.Owner), ct);
        if (await db.Set<ExhibitionRecord>().CountAsync(c => c.Owner == collection.Owner, ct) >= most)
            return CollectionOutcome.LimitReached;
        db.Set<ExhibitionRecord>().Add(new ExhibitionRecord
        {
            Id = collection.Id, Owner = collection.Owner, Title = collection.Title,
            Introduction = collection.Introduction, Visibility = collection.Visibility, ItemsJson = items,
            CoverId = collection.CoverId, UpdatedAt = at, Revision = next
        });
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return saved;
        }
        catch (DbUpdateException error) when
            (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return CollectionOutcome.Conflict;
        }
    }

    public Task DeleteAsync(Guid id, string owner, CancellationToken ct = default) =>
        Own(id, owner).ExecuteDeleteAsync(ct);

    private IQueryable<ExhibitionRecord> Own(Guid id, string owner) =>
        db.Set<ExhibitionRecord>().Where(c => c.Id == id && c.Owner == owner);

    internal static CollectionEntry[] Entries(string json) =>
        JsonSerializer.Deserialize<CollectionEntry[]>(json) ?? [];
}

public sealed class BookmarkStore(AyrportDbContext db) : IBookmarkStore
{
    public async Task<IReadOnlyList<Guid>> ListAsync(string owner, int take, CancellationToken ct = default) =>
        await Of(owner).OrderByDescending(b => b.SavedAt).Select(b => b.GameId).Take(take).ToArrayAsync(ct);

    public async Task<bool> AddAsync(string owner, Guid workId, int most, DateTimeOffset at,
        CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await GameServiceLocks.TakeAsync(db, GameServiceLocks.Bookmarks(owner), ct);
        if (await Of(owner).AnyAsync(b => b.GameId == workId, ct)) return true;
        if (await Of(owner).CountAsync(ct) >= most) return false;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Bookmarks" ("Owner", "GameId", "SavedAt")
            VALUES ({owner}, {workId}, {at}) ON CONFLICT DO NOTHING
            """, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public Task RemoveAsync(string owner, Guid workId, CancellationToken ct = default) =>
        Of(owner).Where(b => b.GameId == workId).ExecuteDeleteAsync(ct);

    private IQueryable<BookmarkRecord> Of(string owner) =>
        db.Set<BookmarkRecord>().Where(b => b.Owner == owner);
}
