using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

public sealed class WorkRepositoryTests
{
    [Theory]
    [InlineData("play", "game")]
    [InlineData("read", "story")]
    public async Task Access_tracks_the_active_version_and_hiding(string action, string category)
    {
        var options = new DbContextOptionsBuilder<AyrportDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AyrportDbContext(options);
        var work = TestVersions.Work("ws_creator");
        (work.Audience, work.IsPublished) = (WorkAudience.Public, true);
        var release = TestVersions.Release(work.Id, TestVersions.Says("Adventure") with
        {
            Action = action, Categories = [category], Creators = [new("Mara Example", "Writer"), new("Jo Example")]
        });
        work.Describe(release);
        work.ActiveReleaseId = release.Id;
        db.Works.Add(work);
        db.WorkReleases.Add(release);
        await db.SaveChangesAsync();

        var repository = new WorkRepository(db, db.People(), ExampleLabels.Catalog, new(() => false));
        var live = (await repository.GetAsync(work.Id))!;
        Assert.True(live.Access.HasValidatedRelease);
        Assert.Equal(("Adventure", action, category), (live.Title, live.Action, Assert.Single(live.Categories)));
        Assert.Equal(["Mara Example", "Jo Example"], live.Creators);
        Assert.Equal(release.CreatedAt, live.ReleasedAt);
        var active = (await repository.GetActiveAsync(work.Id))!;
        Assert.Equal((release.Id, release.Fingerprint, release.PackageBytes, "Adventure"),
            (active.Id, active.Fingerprint, active.Bytes, active.Contents.Title));

        // Another version changes nothing before it is the active one.
        db.WorkReleases.Add(TestVersions.Release(work.Id, TestVersions.Says("Adventure II", "2.0.0")));
        await db.SaveChangesAsync();
        Assert.Equal("Adventure", (await repository.GetActiveAsync(work.Id))!.Contents.Title);

        release.IsValidated = false;
        await db.SaveChangesAsync();
        var gone = (await repository.GetAsync(work.Id))!;
        // Its editors can still test the other version.
        Assert.True(gone.Access is { HasValidatedRelease: false, HasVersion: true });
        Assert.Null(gone.ReleasedAt);
        Assert.Null(await repository.GetActiveAsync(work.Id));

        release.IsValidated = true;
        work.HiddenAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        var hidden = (await repository.GetAsync(work.Id))!.Access;
        Assert.True(hidden is { IsHidden: true, HasValidatedRelease: true });
        work.ActiveReleaseId = null;
        await db.SaveChangesAsync();
        Assert.False((await repository.GetAsync(work.Id))!.Access.HasValidatedRelease);
        Assert.Null(await repository.GetActiveAsync(work.Id));
    }

    [Fact]
    public async Task A_title_is_found_by_its_makers_workspace_and_its_name_there_until_it_is_deleted()
    {
        var options = new DbContextOptionsBuilder<AyrportDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new AyrportDbContext(options);
        var (ours, theirs) = (TestVersions.Work("ws_ours"), TestVersions.Work("ws_theirs"));
        ours.Slug = theirs.Slug = "moon";
        db.Works.AddRange(ours, theirs);
        await db.SaveChangesAsync();
        var repository = new WorkRepository(db, db.People(), ExampleLabels.Catalog, new(() => false));
        Assert.Equal(ours.Id, await repository.FindAsync("ws_ours", "moon"));
        Assert.Equal(theirs.Id, await repository.FindAsync("ws_theirs", "moon"));
        Assert.Null(await repository.FindAsync("ws_ours", "sun"));
        ours.RetiredAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        Assert.Null(await repository.FindAsync("ws_ours", "moon"));
    }
}
