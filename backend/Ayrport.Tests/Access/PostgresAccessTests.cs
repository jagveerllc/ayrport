using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Accounts;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

public sealed class PostgresAccessTests
{
    [PostgresFact]
    public async Task Validation_hiding_and_paid_expiry_are_enforced_by_the_Postgres_projection()
    {
        var connection = PostgresFactAttribute.ServerConnectionString;

        var now = new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
        var accounts = new TestAccounts();
        var workspaceId = accounts.Personal("creator");
        accounts.Publish(workspaceId, now.AddHours(1));
        var options = new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(connection).Options;
        await using var db = new AyrportDbContext(options);
        await db.Database.MigrateAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var workId = await PlayableWorks.SeedAsync(db, workspaceId, WorkAudience.Public);
        var work = await db.Works.SingleAsync(g => g.Id == workId);
        work.FirstPublishedAt = null;
        var release = await db.WorkReleases.SingleAsync(r => r.Id == work.ActiveReleaseId);

        var service = new WorkReadService(new WorkRepository(db, db.People(), ExampleLabels.Catalog, new(() => false)),
            new PlayGrantRepository(db),
            accounts, accounts, new Makers(db.People()), new FixedClock(now));
        Assert.Equal(AccessDecision.Allowed, (await service.ReadAsync(workId, null)).Decision);

        release.IsValidated = false;
        await db.SaveChangesAsync();
        Assert.Equal(AccessDecision.NotFound, (await service.ReadAsync(workId, null)).Decision);

        release.IsValidated = true;
        await db.SaveChangesAsync();
        Assert.Equal(AccessDecision.Allowed, (await service.ReadAsync(workId, null)).Decision);

        work.HiddenAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        Assert.Equal(AccessDecision.NotFound, (await service.ReadAsync(workId, null)).Decision);

        work.HiddenAt = null;
        accounts.Publish(workspaceId, now);
        await db.SaveChangesAsync();
        Assert.Equal(AccessDecision.PublisherOffline, (await service.ReadAsync(workId, null)).Decision);
        await transaction.RollbackAsync();
    }
}
