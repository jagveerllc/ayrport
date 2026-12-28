using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Infrastructure.Works;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

/// <summary>A person's collections and bookmarks stay within their limits, also when several requests come at once.</summary>
public sealed class LibraryLimitsPostgresTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task Requests_at_the_same_time_make_no_more_than_the_limit()
    {
        await using var database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        AyrportDbContext Open() =>
            new(new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options);
        await using var db = Open();
        await db.Database.MigrateAsync();
        var games = new List<Guid>();
        for (var i = 0; i < 6; i++) games.Add(await PlayableGames.SeedAsync(db, "ws_maker", GameAudience.Public));

        async Task<CollectionResult> Collect(Guid id, long revision = 0)
        {
            await using var own = Open();
            return await new CollectionStore(own, own.People()).SaveAsync(
                new StoredCollection(id, "ada", "Tides", "", CollectionVisibility.Private, revision, null, []), [], 2, T0);
        }
        var made = await Task.WhenAll(games.Select(id => Collect(id)));
        Assert.Equal(2, made.Count(result => result is { Outcome: CollectionOutcome.Ok, Value.Revision: 1 }));
        Assert.Equal(4, made.Count(result => result.Outcome == CollectionOutcome.LimitReached));
        // At the limit, a collection that is there still changes.
        var first = made.First(result => result.Outcome == CollectionOutcome.Ok).Value!.Id;
        Assert.Equal(2, (await Collect(first, revision: 1)).Value!.Revision);
        Assert.Equal(CollectionOutcome.Conflict, (await Collect(first, revision: 1)).Outcome);

        async Task<bool> Save(Guid work)
        {
            await using var own = Open();
            return await new BookmarkStore(own).AddAsync("ada", work, 2, T0);
        }
        var saved = await Task.WhenAll(games.Select(Save));
        Assert.Equal(2, saved.Count(done => done));
        // A work that is saved already is no new one.
        Assert.True(await Save(games[Array.IndexOf(saved, true)]));
        Assert.Equal(2, await db.Set<BookmarkRecord>().CountAsync());

        var shared = made.Where(result => result.Outcome == CollectionOutcome.Ok).Select(result => result.Value!.Id).ToArray();
        async Task<bool> Keep(Guid collection)
        {
            await using var own = Open();
            return await new BookmarkStore(own).AddCollectionAsync("bea", collection, 1, T0);
        }
        var kept = await Task.WhenAll(shared.Select(Keep));
        Assert.Equal(1, kept.Count(done => done));
        Assert.True(await Keep(shared[Array.IndexOf(kept, true)]));
        Assert.Equal(1, await db.Set<SavedCollectionRecord>().CountAsync());
        Assert.Empty(await new BookmarkStore(db).ListCollectionsAsync("ada", 10));
    }
}
