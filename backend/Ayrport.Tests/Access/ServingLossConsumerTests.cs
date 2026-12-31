using Ayrport.Api.Storage;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Ayrport.Tests.TestSupport.StubAccounts;

namespace Ayrport.Tests.Access;

public sealed class ServingLossConsumerTests
{
    private static readonly DateTimeOffset Effective = DateTimeOffset.Parse("2026-11-02T12:00:00Z");

    [PostgresFact]
    public async Task Concurrent_consumers_take_titles_offline_once_and_move_the_position_with_them()
    {
        await using var database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        // A later publication survives this delayed event. An edit of an older one is no new publication.
        await using var services = await StartAsync(database, ("never-published", null), ("later", Effective.AddMinutes(1)),
            ("edited", Effective));
        var consumer = Consumer(services, new(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Matches($"^{ApiUrl}v1/entitlements/events\\?after=[01]&limit=100$", request.RequestUri!.AbsoluteUri);
            return Json(request.RequestUri.Query.Contains("after=0", StringComparison.Ordinal)
                ? """{"events":[{"id":1,"workspaceId":"ws_creator","product":"ayrport","kind":"serving_lost","effectiveAt":"2026-11-02T12:00:00Z"}],"nextCursor":1}"""
                : """{"events":[],"nextCursor":1}""");
        }));

        // The one that comes second either sees the new position or fails on it and tries again later.
        var results = await Task.WhenAll(TryAsync(consumer), TryAsync(consumer));
        Assert.Equal(1, results.Sum());
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            Assert.Equal("later", (await db.Works.SingleAsync(g => g.IsPublished)).Slug);
            Assert.Equal(1, (await db.Set<FeedCursor>().SingleAsync()).Position);
            // An empty page doesn't touch what was published again meanwhile.
            await db.Works.ExecuteUpdateAsync(set => set.SetProperty(g => g.IsPublished, true));
        }
        Assert.Equal(0, await consumer.ConsumeOnceAsync());
        await using (var scope = services.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().Works.AllAsync(g => g.IsPublished));
    }

    [PostgresTheory]
    [InlineData("""{"events":[{"id":1,"workspaceId":"ws_creator","product":"other","kind":"serving_lost","effectiveAt":"2026-11-02T12:00:00Z"}],"nextCursor":1}""")]
    [InlineData("""{"events":[{"id":1,"workspaceId":"ws_creator","product":"ayrport","kind":"renamed","effectiveAt":"2026-11-02T12:00:00Z"}],"nextCursor":1}""")]
    [InlineData("""{"events":[{"id":1,"workspaceId":"ws_creator","product":"ayrport","kind":"serving_lost","effectiveAt":"2026-11-02T12:00:00Z"}],"nextCursor":7}""")]
    [InlineData("""{"events":[],"nextCursor":5}""")]
    [InlineData("""{"nextCursor":0}""")]
    [InlineData("not json")]
    public async Task A_broken_page_changes_nothing_and_keeps_the_position(string page)
    {
        await using var database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        await using var services = await StartAsync(database, ("kept-game", null));

        await Assert.ThrowsAsync<AccountsUnavailableException>(() => Consumer(services, new(_ => Json(page))).ConsumeOnceAsync());

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        Assert.True((await db.Works.SingleAsync()).IsPublished);
        Assert.False(await db.Set<FeedCursor>().AnyAsync(c => c.Position != 0));
    }

    private static async Task<int> TryAsync(ServingLossConsumer consumer)
    {
        try
        {
            return await consumer.ConsumeOnceAsync();
        }
        catch (DbUpdateException)
        {
            return 0;
        }
    }

    private static ServingLossConsumer Consumer(ServiceProvider services, StubAccounts accounts) =>
        new(services.GetRequiredService<IServiceScopeFactory>(), accounts.Transport, App, TimeProvider.System,
            NullLogger<ServingLossConsumer>.Instance);

    private static async Task<ServiceProvider> StartAsync(TemporaryDatabase database, params (string Slug, DateTimeOffset? PublishedAt)[] works)
    {
        var services = new ServiceCollection()
            .AddDbContext<AyrportDbContext>(o => o.UseNpgsql(database.ConnectionString))
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        await db.Database.MigrateAsync();
        db.Works.AddRange(works.Select(work => new WorkRecord
        {
            Id = Guid.NewGuid(), WorkspaceId = "ws_creator", Slug = work.Slug, Title = work.Slug, Description = "",
            Audience = WorkAudience.Public, IsPublished = true, PublishedAt = work.PublishedAt,
            CreatedAt = Effective.AddDays(-3), UpdatedAt = Effective.AddDays(1)
        }));
        await db.SaveChangesAsync();
        return services;
    }
}
