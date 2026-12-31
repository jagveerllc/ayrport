using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Accounts;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ayrport.Infrastructure.Works;

public sealed class CollectionStore(AyrportDbContext db, ProfileDirectory people, FoundingCatalogOptions? founding = null) : ICollectionStore
{
    /// <summary>
    /// The collections the viewer may see: their own, public ones and, opened by its address
    /// (<paramref name="byAddress"/>), an unlisted one.
    /// </summary>
    /// <param name="seen">Whom the viewer sees.</param>
    internal static IQueryable<ExhibitionRecord> Visible(AyrportDbContext db, string? viewer, IQueryable<Profile> seen,
        bool byAddress, FoundingCatalogOptions? founding = null)
    {
        var curated = founding?.Enabled == true;
        var owners = founding?.PublisherSubjects ?? [];
        return db.Set<ExhibitionRecord>().AsNoTracking().Where(c => c.Owner == viewer ||
            (!curated || owners.Contains(c.Owner)) && (c.Visibility == CollectionVisibility.Public ||
                byAddress && c.Visibility == CollectionVisibility.Unlisted) &&
            c.HiddenAt == null && seen.Any(p => p.Sub == c.Owner) &&
            !db.DeletedAccounts.Any(a => a.Subject == c.Owner));
    }

    /// <summary>What a list for everyone has: public collections in which there is something to open.</summary>
    private IQueryable<ExhibitionRecord> Listed(string? viewer, IQueryable<Profile> seen)
    {
        var works = Works(seen);
        return Visible(db, viewer, seen, byAddress: false, founding).Where(c => c.Visibility == CollectionVisibility.Public &&
            c.HiddenAt == null && works.Any(g => c.WorkIds.Contains(g.Id)));
    }

    private IQueryable<WorkRecord> Works(IQueryable<Profile> seen) => db.Works.PublishedArtifacts(db.WorkReleases).Where(g =>
        g.Audience == WorkAudience.Public && g.LiveSuitability == ContentRating.General && seen.Any(p => p.Id == g.WorkspaceId));

    /// <summary>The most collections that one search looks at, the newest first.</summary>
    private const int MaxSearched = 5000;

    /// <summary>The most works that a word of a search finds collections through.</summary>
    private const int MaxNamed = 500;

    public async Task<CollectionMatches> PageAsync(CollectionSearch search, string? viewer, CancellationToken ct = default)
    {
        var me = await people.FindIdAsync(viewer, ct);
        var seen = people.VisibleTo(me);
        var (words, color, maker, mine, following, sort, (page, at)) = search;
        var found = mine ? db.Set<ExhibitionRecord>().AsNoTracking().Where(c => c.Owner == viewer)
            : Listed(viewer, seen);
        if (maker is not null) found = found.Where(c => seen.Any(p => p.Id == maker && p.Sub == c.Owner));
        if (following)
            found = found.Where(c => db.Set<Profile>().Any(p => p.Sub == c.Owner && db.Set<ProfileRelation>().Any(r =>
                r.SourceId == me && r.Kind == RelationKinds.Follow && r.TargetId == p.Id)));
        foreach (var word in words)
        {
            var pattern = CatalogNames.Containing(word);
            var named = await Works(seen).Where(g => EF.Functions.ILike(g.LiveNames, pattern, "\\"))
                .OrderByDescending(g => g.FirstPublishedAt).Take(MaxNamed).Select(g => g.Id).ToArrayAsync(ct);
            found = found.Where(c => EF.Functions.ILike(c.Title, pattern, "\\") || EF.Functions.ILike(c.Introduction, pattern, "\\") ||
                c.WorkIds.Any(id => named.Contains(id)) ||
                seen.Any(p => p.Sub == c.Owner && (EF.Functions.ILike("@" + p.Handle, pattern, "\\") ||
                    EF.Functions.ILike(p.Name!, pattern, "\\"))));
        }
        var keys = (await found.Where(c => c.UpdatedAt <= at).OrderByDescending(c => c.UpdatedAt).ThenBy(c => c.Id).Take(MaxSearched)
                .Select(c => new { c.Id, c.Title, c.Color }).ToArrayAsync(ct))
            .Select(c => (c.Id, Family: ColorFamilies.Of(c.Color), Named: words.All(word => c.Title.Contains(word, StringComparison.OrdinalIgnoreCase))))
            .ToArray();
        var matches = color is null ? keys : [.. keys.Where(k => k.Family == color)];
        // The ones with the words in their title come first. Both orders keep the newest first where they decide nothing.
        var order = sort == CollectionSorts.Shuffle ? matches.OrderBy(k => Dealt(k.Id, at)) : matches.OrderByDescending(k => k.Named);
        var ids = order.Skip(page * CollectionSearch.Size).Take(CollectionSearch.Size).Select(k => k.Id).ToArray();
        return new CollectionMatches(await LoadAsync(db.Set<ExhibitionRecord>().AsNoTracking(), ids, ct),
            matches.Length > (page + 1) * CollectionSearch.Size, matches.Length,
            [.. ColorFamilies.All.Where(family => keys.Any(k => k.Family == family))]);
    }

    public async Task<IReadOnlyList<StoredCollection>> FindVisibleAsync(IReadOnlyList<Guid> ids, string? viewer,
        CancellationToken ct = default) =>
        ids.Count == 0 ? [] : await LoadAsync(Visible(db, viewer, await people.SeenByAsync(viewer, ct), byAddress: true, founding), ids, ct);

    /// <summary>A place in the shuffled list that began at <paramref name="at"/>: the same on every server, whatever is added meanwhile.</summary>
    private static ulong Dealt(Guid id, DateTimeOffset at)
    {
        Span<byte> bytes = stackalloc byte[24];
        id.TryWriteBytes(bytes);
        BinaryPrimitives.WriteInt64LittleEndian(bytes[16..], at.UtcTicks);
        return BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(bytes));
    }

    /// <summary>Those of <paramref name="ids"/> that are among <paramref name="collections"/>, in that order.</summary>
    private async Task<IReadOnlyList<StoredCollection>> LoadAsync(IQueryable<ExhibitionRecord> collections, IReadOnlyList<Guid> ids,
        CancellationToken ct)
    {
        var rows = await With(collections.Where(c => ids.Contains(c.Id))).ToDictionaryAsync(x => x.Row.Id, ct);
        var pictures = (await CollectionCoverStore.UploadsAsync(db, rows.Keys, ct)).ToLookup(p => p.CollectionId);
        return [.. ids.Where(rows.ContainsKey).Select(id =>
        {
            var row = rows[id].Row;
            var uploads = pictures[id].ToArray();
            return new StoredCollection(row.Id, row.Owner, row.Title, row.Introduction, row.Visibility, row.Revision, row.CoverId,
                Entries(row.ItemsJson), rows[id].Hidden, rows[id].Maker?.Summary(), row.Color,
                uploads.Select(u => u.Picture).FirstOrDefault(p => p is not null),
                uploads.Select(u => u.Upload).FirstOrDefault(u => u is not null));
        })];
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
        await Listed(viewer: null, people.VisibleTo(null)).OrderByDescending(c => c.UpdatedAt).Take(most)
            .Select(c => new CollectionPage(c.Id, c.UpdatedAt)).ToArrayAsync(ct);

    public async Task<StoredCollection?> FindVisibleAsync(Guid id, string? viewer, CancellationToken ct = default) =>
        (await FindVisibleAsync([id], viewer, ct)).SingleOrDefault();

    public Task<OwnCollection?> FindOwnAsync(Guid id, string owner, CancellationToken ct = default) =>
        Own(id, owner).Select(c => new OwnCollection(c.Revision, c.Visibility, c.CoverId, Entries(c.ItemsJson))).SingleOrDefaultAsync(ct);

    public async Task<CollectionResult> SaveAsync(StoredCollection collection, int most, DateTimeOffset at,
        CancellationToken ct = default)
    {
        var items = JsonSerializer.Serialize(collection.Entries);
        var works = collection.Entries.Select(e => e.Id).ToArray();
        var next = collection.Revision + 1;
        var saved = new CollectionResult(CollectionOutcome.Ok, new CollectionSaved(collection.Id, next));
        if (collection.Revision != 0)
        {
            if (await Own(collection.Id, collection.Owner).Where(c => c.Revision == collection.Revision)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.Title, collection.Title)
                    .SetProperty(c => c.Introduction, collection.Introduction)
                    .SetProperty(c => c.Visibility, collection.Visibility)
                    .SetProperty(c => c.ItemsJson, items)
                    .SetProperty(c => c.WorkIds, works)
                    .SetProperty(c => c.CoverId, collection.CoverId)
                    .SetProperty(c => c.Color, collection.Color)
                    .SetProperty(c => c.UpdatedAt, at)
                    .SetProperty(c => c.Revision, next), ct) == 0) return CollectionOutcome.Conflict;
            // Its owner saw that their last upload could not be used.
            await CollectionCoverStore.DropAsync(db.WorkMedia.Where(m => m.CollectionId == collection.Id &&
                m.Status == WorkMediaStatus.Failed), at, ct);
            return saved;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await WorkServiceLocks.TakeAsync(db, WorkServiceLocks.Collections(collection.Owner), ct);
        if (await db.Set<ExhibitionRecord>().CountAsync(c => c.Owner == collection.Owner, ct) >= most)
            return CollectionOutcome.LimitReached;
        db.Set<ExhibitionRecord>().Add(new ExhibitionRecord
        {
            Id = collection.Id, Owner = collection.Owner, Title = collection.Title,
            Introduction = collection.Introduction, Visibility = collection.Visibility, ItemsJson = items,
            WorkIds = works, CoverId = collection.CoverId, Color = collection.Color, UpdatedAt = at, Revision = next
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

    public async Task DeleteAsync(Guid id, string owner, DateTimeOffset at, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The collection first: an upload that is just being added holds its row, and is found then.
        if (await Own(id, owner).ExecuteDeleteAsync(ct) == 1)
            await CollectionCoverStore.DropAsync(db.WorkMedia.Where(m => m.CollectionId == id), at, ct);
        await transaction.CommitAsync(ct);
    }

    private IQueryable<ExhibitionRecord> Own(Guid id, string owner) =>
        db.Set<ExhibitionRecord>().Where(c => c.Id == id && c.Owner == owner);

    internal static CollectionEntry[] Entries(string json) =>
        JsonSerializer.Deserialize<CollectionEntry[]>(json) ?? [];
}

/// <summary>The pictures of collections. They are rows of the titles' pictures, so the same worker checks and cleans them.</summary>
public sealed class CollectionCoverStore(AyrportDbContext db) : ICollectionCoverStore
{
    public Task<MediaOutcome> AddAsync(NewCollectionCover cover, bool privateOnly, CancellationToken ct = default) =>
        ChangeAsync(cover.CollectionId, cover.Owner, privateOnly, async uploads =>
        {
            // The cover stays until the new picture is ready. An upload that never got there makes room for it.
            await DropAsync(uploads.Where(m => m.Status != WorkMediaStatus.Ready), cover.At, ct);
            db.WorkMedia.Add(new WorkMediaRecord
            {
                Id = cover.Id, CollectionId = cover.CollectionId, Kind = WorkMediaKind.Cover, AltText = cover.AltText,
                Status = WorkMediaStatus.Pending, SourceFormat = cover.Header.Format, SourceWidth = cover.Header.Width,
                SourceHeight = cover.Header.Height, SourceBytes = cover.Bytes, SourceSha256 = cover.Sha256,
                CreatedBySubject = cover.Owner, CreatedAt = cover.At
            });
            await db.SaveChangesAsync(ct);
        }, ct);

    public Task<MediaOutcome> RemoveAsync(Guid collectionId, string owner, bool privateOnly, DateTimeOffset at,
        CancellationToken ct = default) =>
        ChangeAsync(collectionId, owner, privateOnly, uploads => DropAsync(uploads, at, ct), ct);

    /// <summary>One change at a time per collection, while it exists and is the owner's.</summary>
    private async Task<MediaOutcome> ChangeAsync(Guid id, string owner, bool privateOnly, Func<IQueryable<WorkMediaRecord>, Task> change,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var visibility = await db.Database.SqlQuery<string>(
            $"""SELECT "Visibility" AS "Value" FROM "Exhibitions" WHERE "Id" = {id} AND "Owner" = {owner} FOR NO KEY UPDATE""")
            .ToListAsync(ct);
        if (visibility.Count == 0) return MediaOutcome.NotFound;
        if (privateOnly && visibility[0] != CollectionVisibility.Private) return MediaOutcome.PublishRequired;
        await change(db.WorkMedia.Where(m => m.CollectionId == id));
        await transaction.CommitAsync(ct);
        return MediaOutcome.Ok;
    }

    /// <summary>Hides these at once. The cleanup worker removes their files and rows.</summary>
    internal static Task<int> DropAsync(IQueryable<WorkMediaRecord> pictures, DateTimeOffset at, CancellationToken ct) =>
        pictures.Where(m => m.DeletedAt == null).ExecuteUpdateAsync(set => set.SetProperty(m => m.DeletedAt, at), ct);

    internal sealed record Uploaded(Guid CollectionId, CollectionPicture? Picture, CoverUpload? Upload);

    /// <summary>The covers of these collections, and the uploads that aren't one.</summary>
    internal static async Task<IReadOnlyList<Uploaded>> UploadsAsync(AyrportDbContext db, IEnumerable<Guid> collections, CancellationToken ct)
    {
        var ids = collections.ToArray();
        var rows = await db.WorkMedia.AsNoTracking().Where(m => m.CollectionId != null && ids.Contains(m.CollectionId.Value) && m.DeletedAt == null)
            .Select(m => new
            {
                CollectionId = m.CollectionId!.Value, m.Id, m.AltText, m.Status, m.ErrorCode,
                Renditions = db.WorkMediaRenditions.Where(r => r.MediaId == m.Id)
                    .Select(r => new WorkMediaRendition(r.Name, r.Width, r.Height, r.Bytes, r.Sha256)).ToList()
            }).ToListAsync(ct);
        return [.. rows.Select(m => m.Status == WorkMediaStatus.Ready
            ? new Uploaded(m.CollectionId, new CollectionPicture(m.Id, m.AltText, m.Renditions), null)
            : new Uploaded(m.CollectionId, null, new CoverUpload(m.Status, m.ErrorCode)))];
    }
}

public sealed class BookmarkStore(AyrportDbContext db) : IBookmarkStore
{
    public async Task<IReadOnlyList<Guid>> ListAsync(string owner, int take, CancellationToken ct = default) =>
        await Of(owner).OrderByDescending(b => b.SavedAt).Select(b => b.WorkId).Take(take).ToArrayAsync(ct);

    public async Task<bool> AddAsync(string owner, Guid workId, int most, DateTimeOffset at,
        CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await WorkServiceLocks.TakeAsync(db, WorkServiceLocks.Bookmarks(owner), ct);
        if (await Of(owner).AnyAsync(b => b.WorkId == workId, ct)) return true;
        if (await Of(owner).CountAsync(ct) >= most) return false;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Bookmarks" ("Owner", "WorkId", "SavedAt")
            VALUES ({owner}, {workId}, {at}) ON CONFLICT DO NOTHING
            """, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public Task RemoveAsync(string owner, Guid workId, CancellationToken ct = default) =>
        Of(owner).Where(b => b.WorkId == workId).ExecuteDeleteAsync(ct);

    public async Task<IReadOnlyList<Guid>> ListCollectionsAsync(string owner, int take, CancellationToken ct = default) =>
        await CollectionsOf(owner).OrderByDescending(b => b.SavedAt).Select(b => b.CollectionId).Take(take).ToArrayAsync(ct);

    public async Task<bool> AddCollectionAsync(string owner, Guid collectionId, int most, DateTimeOffset at,
        CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await WorkServiceLocks.TakeAsync(db, WorkServiceLocks.Bookmarks(owner), ct);
        if (await CollectionsOf(owner).AnyAsync(b => b.CollectionId == collectionId, ct)) return true;
        if (await CollectionsOf(owner).CountAsync(ct) >= most) return false;
        // One that is deleted at this moment has nothing to be saved any more.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SavedCollections" ("Owner", "CollectionId", "SavedAt")
            SELECT {owner}, "Id", {at} FROM "Exhibitions" WHERE "Id" = {collectionId} FOR KEY SHARE ON CONFLICT DO NOTHING
            """, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public Task RemoveCollectionAsync(string owner, Guid collectionId, CancellationToken ct = default) =>
        CollectionsOf(owner).Where(b => b.CollectionId == collectionId).ExecuteDeleteAsync(ct);

    private IQueryable<BookmarkRecord> Of(string owner) =>
        db.Set<BookmarkRecord>().Where(b => b.Owner == owner);

    private IQueryable<SavedCollectionRecord> CollectionsOf(string owner) =>
        db.Set<SavedCollectionRecord>().Where(b => b.Owner == owner);
}
