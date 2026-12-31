using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Infrastructure.Works;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Application;

/// <summary>
/// The versions of a title in the studio: who lists and reads them, and what removing one is refused for.
/// </summary>
public sealed class ReleaseHandlersTests
{
    private const string Workspace = "ws_studio";
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeStudioWorks store = new();
    private readonly FakeReleases releases = new();
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly FakeMemberships memberships = new FakeMemberships()
        .With(Workspace, "editor", WorkspaceRole.Member).With(Workspace, "viewer", WorkspaceRole.Viewer);
    private readonly FixedClock clock = new(Now);

    private (EditableWork Work, EditableRelease Release) PublicWork(int revision = 2)
    {
        var work = store.Add(new EditableWork(Workspace, WorkAudience.Public) { MetadataRevision = revision });
        var release = new EditableRelease(work.Id) { CreatedAt = Now.AddDays(-1) };
        releases.Releases.Add(release);
        work.ActiveReleaseId = release.Id;
        return (work, release);
    }

    [Fact]
    public async Task The_list_shows_checked_versions_with_what_they_say_newest_first_to_editors()
    {
        var (work, active) = PublicWork();
        active.Contents = TestVersions.Says("Night boat", "1.1.0") with { Date = "2026-11-24", Changes = "Faster." };
        var older = new EditableRelease(work.Id) { CreatedAt = Now.AddDays(-3) };
        var previous = new EditableRelease(work.Id) { CreatedAt = Now.AddDays(-2), SourceBytes = 300 };
        releases.Releases.AddRange([older, previous, new EditableRelease(work.Id, validated: false)]);
        releases.Sizes[active.Id] = 1234;
        var handler = new ListReleasesQueryHandler(store, releases, memberships);
        async Task<StudioResult<IReadOnlyList<WorkReleaseView>>> List(string? subject, string workspace = Workspace) =>
            await handler.Handle(new ListReleasesQuery(subject, workspace, work.Id), CancellationToken.None);

        var list = (await List("editor")).Value!;

        Assert.Equal([(active.Id, 1234, false), (previous.Id, 0, true), (older.Id, 0, false)],
            list.Select(release => (release.Id, release.Bytes, release.Source)));
        var newest = list[0];
        Assert.Equal((active.Version, active.Fingerprint, active.Sha256, active.PackageBytes, "Night boat", "2026-11-24", "Faster."),
            (newest.Version, newest.Fingerprint, newest.Sha256, newest.PackageBytes, newest.Title, newest.Date, newest.Changes));
        Assert.Equal("1.1.0", newest.File.GetProperty("version").GetString());
        foreach (var (subject, workspace) in new[] { ("viewer", Workspace), (null, Workspace), ("editor", "ws_other") })
            Assert.Equal(StudioOutcome.NotFound, (await List(subject, workspace)).Outcome);
    }

    [Fact]
    public async Task Only_editors_read_what_is_in_a_version()
    {
        var (work, active) = PublicWork();
        var handler = new ReadVersionQueryHandler(store, releases, memberships);
        async Task<StudioResult<StoredVersion>> Read(string? subject, string workspace = Workspace) =>
            await handler.Handle(new ReadVersionQuery(subject, workspace, work.Id, active.Id), CancellationToken.None);

        Assert.Equal(StudioOutcome.ReleaseNotFound, (await Read("editor")).Outcome);
        releases.Stored = new(active.Id, default, []);
        Assert.Same(releases.Stored, (await Read("editor")).Value);
        foreach (var (subject, workspace) in new[] { ("viewer", Workspace), (null, Workspace), ("editor", "ws_other") })
            Assert.Equal(StudioOutcome.NotFound, (await Read(subject, workspace)).Outcome);
    }

    [Fact]
    public async Task Removing_an_inactive_release_is_idempotent_and_never_removes_the_active_one()
    {
        var (work, active) = PublicWork();
        var other = new EditableRelease(work.Id);
        releases.Releases.Add(other);
        await using var db = new AyrportDbContext(new DbContextOptionsBuilder<AyrportDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var handler = new DeleteReleaseCommandHandler(store, releases, new DraftStore(db),
            memberships, unitOfWork, clock);
        DeleteReleaseCommand Delete(Guid releaseId, string subject = "editor") => new(subject, Workspace, work.Id, releaseId);

        Assert.Equal(StudioOutcome.NotFound, await handler.Handle(Delete(other.Id, "viewer"), CancellationToken.None));
        work.IsHidden = true;
        Assert.Equal(StudioOutcome.Hidden, await handler.Handle(Delete(other.Id), CancellationToken.None));
        Assert.True(other.IsValidated);
        Assert.Equal(0, unitOfWork.Saved);
        work.IsHidden = false;
        Assert.Equal(StudioOutcome.ActiveRelease, await handler.Handle(Delete(active.Id), CancellationToken.None));
        Assert.Equal(StudioOutcome.ReleaseNotFound, await handler.Handle(Delete(Guid.NewGuid()), CancellationToken.None));
        Assert.True(other.IsValidated);

        Assert.Equal(StudioOutcome.Ok, await handler.Handle(Delete(other.Id), CancellationToken.None));
        Assert.False(other.IsValidated);
        Assert.Null(other.Contents);
        Assert.Equal(Now, work.UpdatedAt);
        Assert.Equal(1, unitOfWork.Saved);
        Assert.Equal(1, unitOfWork.Committed);

        // Already being removed: the same answer, nothing written.
        Assert.Equal(StudioOutcome.Ok, await handler.Handle(Delete(other.Id), CancellationToken.None));
        Assert.Equal(1, unitOfWork.Saved);

        var third = new EditableRelease(work.Id);
        releases.Releases.Add(third);
        unitOfWork.Saves.Enqueue(new SaveResult(SaveConflict.Concurrency));
        Assert.Equal(StudioOutcome.Conflict, await handler.Handle(Delete(third.Id), CancellationToken.None));
    }
}
