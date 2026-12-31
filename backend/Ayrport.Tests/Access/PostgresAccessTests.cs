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
        var workId = Guid.NewGuid();
        var releaseId = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(connection).Options;
        await using var db = new AyrportDbContext(options);
        await db.Database.MigrateAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.KnowAsync(workspaceId);
        var work = new WorkRecord
        {
            Id = workId, WorkspaceId = workspaceId, Slug = "test-" + workId.ToString("N"),
            Title = "Postgres test", Description = "Test", Audience = WorkAudience.Public,
            IsPublished = true, ActiveReleaseId = releaseId, MetadataRevision = 1,
            CreatedAt = now, UpdatedAt = now
        };
        db.Works.Add(work);
        var release = new WorkReleaseRecord
        {
            ArtifactJson = Ayrport.Application.Works.ArtifactOutput.DefaultManifest,
            Id = releaseId, WorkId = workId, Sha256 = new string('a', 64), StorageKey = "test/release",
            IsValidated = true, CreatedAt = now, ValidatedAt = now
        };
        db.WorkReleases.Add(release);
        await db.SaveChangesAsync();

        var service = new WorkReadService(new WorkRepository(db, db.People(), ExampleLabels.Catalog, new(() => false)), new PlayGrantRepository(db),
            accounts, accounts, new Makers(db.People()), new FixedClock(now));
        Assert.Equal(AccessDecision.Allowed, (await service.ReadAsync(workId, null)).Decision);

        release.IsValidated = false;
        await db.SaveChangesAsync();
        Assert.Equal(AccessDecision.NotFound, (await service.ReadAsync(workId, null)).Decision);

        release.IsValidated = true;
        work.MetadataRevision = work.LiveMetadataRevision = 2;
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

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
