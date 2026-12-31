using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Infrastructure.Works;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Application;

/// <summary>
/// Validated releases, version labels, notes, removal and conflicts in the studio.
/// </summary>
public sealed class ReleaseHandlersTests
{
    private const string Workspace = "ws_studio";
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeStudioGames store = new();
    private readonly FakeReleases releases = new();
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly FakeMemberships memberships = new FakeMemberships()
        .With(Workspace, "editor", WorkspaceRole.Member).With(Workspace, "viewer", WorkspaceRole.Viewer);
    private readonly FakeEntitlements entitlements = new FakeEntitlements()
        .With(new PublishingEntitlement(Workspace, true, Now.AddDays(30)));
    private readonly FixedClock clock = new(Now);

    private (EditableGame Game, EditableRelease Release) PublicGame(int revision = 2)
    {
        var game = store.Add(new EditableGame(Workspace, GameAudience.Public) { MetadataRevision = revision });
        var release = new EditableRelease(game.Id) { CreatedAt = Now.AddDays(-1) };
        releases.Releases.Add(release);
        game.ActiveReleaseId = release.Id;
        return (game, release);
    }

    [Fact]
    public async Task The_release_list_shows_validated_releases_with_their_size_and_details_newest_first()
    {
        var (game, active) = PublicGame();
        game.LiveMetadataRevision = 2;
        active.Version = "1.1";
        active.Notes = "Faster.\nFewer bugs.";
        var older = new EditableRelease(game.Id) { CreatedAt = Now.AddDays(-3), Sha256 = new string('b', 64) };
        var previous = new EditableRelease(game.Id) { CreatedAt = Now.AddDays(-2), Sha256 = new string('c', 64) };
        releases.Releases.AddRange([older, previous, new EditableRelease(game.Id, validated: false)]);
        releases.Sizes[active.Id] = 1234;
        var handler = new ListReleasesQueryHandler(store, releases, memberships);

        var list = await handler.Handle(new ListReleasesQuery("editor", Workspace, game.Id), CancellationToken.None);

        var profile = new ArtifactProfile("explore", [], [], [], []);
        Assert.Equal([
            new GameReleaseView(active.Id, active.CreatedAt, active.Sha256, 1234, "1.1", "Faster.\nFewer bugs.", profile),
            new GameReleaseView(previous.Id, previous.CreatedAt, previous.Sha256, 0, Artifact: profile),
            new GameReleaseView(older.Id, older.CreatedAt, older.Sha256, 0, Artifact: profile)
        ], list.Value);
        Assert.Equal(StudioOutcome.NotFound,
            (await handler.Handle(new ListReleasesQuery("viewer", Workspace, game.Id), CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.NotFound,
            (await handler.Handle(new ListReleasesQuery("editor", "ws_other", game.Id), CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.NotFound,
            (await handler.Handle(new ListReleasesQuery(null, Workspace, game.Id), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task Removing_an_inactive_release_is_idempotent_and_never_removes_the_active_one()
    {
        var (game, active) = PublicGame();
        var other = new EditableRelease(game.Id);
        releases.Releases.Add(other);
        await using var db = new AyrportDbContext(new DbContextOptionsBuilder<AyrportDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var handler = new DeleteReleaseCommandHandler(store, releases, new DraftStore(db),
            memberships, unitOfWork, clock);
        DeleteReleaseCommand Delete(Guid releaseId, string subject = "editor") => new(subject, Workspace, game.Id, releaseId);

        Assert.Equal(StudioOutcome.NotFound, await handler.Handle(Delete(other.Id, "viewer"), CancellationToken.None));
        game.IsHidden = true;
        Assert.Equal(StudioOutcome.Hidden, await handler.Handle(Delete(other.Id), CancellationToken.None));
        Assert.True(other.IsValidated);
        Assert.Equal(0, unitOfWork.Saved);
        game.IsHidden = false;
        Assert.Equal(StudioOutcome.ActiveRelease, await handler.Handle(Delete(active.Id), CancellationToken.None));
        Assert.Equal(StudioOutcome.ReleaseNotFound, await handler.Handle(Delete(Guid.NewGuid()), CancellationToken.None));
        Assert.True(other.IsValidated);

        Assert.Equal(StudioOutcome.Ok, await handler.Handle(Delete(other.Id), CancellationToken.None));
        Assert.False(other.IsValidated);
        Assert.Equal(Now, game.UpdatedAt);
        Assert.Equal(1, unitOfWork.Saved);
        Assert.Equal(1, unitOfWork.Committed);

        // Already being removed: the same answer, nothing written.
        Assert.Equal(StudioOutcome.Ok, await handler.Handle(Delete(other.Id), CancellationToken.None));
        Assert.Equal(1, unitOfWork.Saved);

        var third = new EditableRelease(game.Id);
        releases.Releases.Add(third);
        unitOfWork.Saves.Enqueue(new SaveResult(SaveConflict.Concurrency));
        Assert.Equal(StudioOutcome.Conflict, await handler.Handle(Delete(third.Id), CancellationToken.None));
    }

    [Fact]
    public async Task Publishers_can_update_the_version_and_notes_on_active_and_inactive_releases()
    {
        var (game, active) = PublicGame();
        var other = new EditableRelease(game.Id) { CreatedAt = Now.AddDays(-2), Sha256 = new string('b', 64) };
        releases.Releases.Add(other);
        var handler = new UpdateReleaseDetailsCommandHandler(store, releases, memberships, entitlements, unitOfWork,
            clock);
        UpdateReleaseDetailsCommand Update(Guid releaseId, string? version, string? notes, string subject = "editor") =>
            new(subject, Workspace, game.Id, releaseId, version, notes);

        var set = await handler.Handle(Update(other.Id, "  1.2.0 ", "Faster.\r\n\r\nNew level. "),
            CancellationToken.None);
        Assert.Equal(StudioOutcome.Ok, set.Outcome);
        Assert.Equal(("1.2.0", "Faster.\n\nNew level."), (other.Version, other.Notes));
        Assert.Equal(("1.2.0", "Faster.\n\nNew level."),
            (set.Value!.Version, set.Value.Notes));
        Assert.Equal(Now, game.UpdatedAt);
        Assert.Equal(1, unitOfWork.Saved);

        // Null leaves a field as it is; empty clears it.
        await handler.Handle(Update(other.Id, null, ""), CancellationToken.None);
        Assert.Equal(("1.2.0", (string?)null), (other.Version, other.Notes));

        // The same values are idempotent, including on a published game.
        game.IsPublished = true;
        Assert.Equal(StudioOutcome.Ok,
            (await handler.Handle(Update(active.Id, "1.0", "Live notes"), CancellationToken.None)).Outcome);
        var saved = unitOfWork.Saved;
        var same = await handler.Handle(Update(active.Id, "1.0", "Live notes"), CancellationToken.None);
        Assert.Equal(StudioOutcome.Ok, same.Outcome);
        Assert.Equal(saved, unitOfWork.Saved);
        Assert.Equal(("1.0", "Live notes"), (active.Version, active.Notes));
        Assert.True(game.IsPublished);
    }

    [Fact]
    public async Task Release_details_check_the_game_then_the_publisher_then_hiding_then_the_release()
    {
        var (game, release) = PublicGame();
        var removed = new EditableRelease(game.Id, validated: false);
        releases.Releases.Add(removed);
        var handler = new UpdateReleaseDetailsCommandHandler(store, releases, memberships, entitlements, unitOfWork,
            clock);
        Task<StudioOutcome> Update(string? subject, Guid? gameId = null, Guid? releaseId = null,
            string workspace = Workspace) =>
            handler.Handle(new UpdateReleaseDetailsCommand(subject, workspace, gameId ?? game.Id,
                releaseId ?? release.Id, "2.0", null), CancellationToken.None).ContinueWith(t => t.Result.Outcome);

        Assert.Equal(StudioOutcome.NotFound, await Update("editor", Guid.NewGuid()));
        Assert.Equal(StudioOutcome.NotFound, await Update("editor", workspace: "ws_other"));
        Assert.Equal(StudioOutcome.NotFound, await Update("stranger"));
        Assert.Equal(StudioOutcome.Forbidden, await Update("viewer"));
        Assert.Equal(StudioOutcome.ReleaseNotFound, await Update("editor", releaseId: removed.Id));
        Assert.Equal(StudioOutcome.ReleaseNotFound, await Update("editor", releaseId: Guid.NewGuid()));
        game.IsHidden = true;
        Assert.Equal(StudioOutcome.Hidden, await Update("editor"));
        game.IsHidden = false;
        entitlements.With(new PublishingEntitlement(Workspace, true, Now.AddDays(-1)));
        Assert.Equal(StudioOutcome.PublisherOffline, await Update("editor"));
        Assert.Null(release.Version);
        Assert.Equal(0, unitOfWork.Saved);

        entitlements.With(new PublishingEntitlement(Workspace, true, Now.AddDays(30)));
        unitOfWork.Saves.Enqueue(new SaveResult(SaveConflict.Concurrency));
        Assert.Equal(StudioOutcome.Conflict, await Update("editor"));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("v1.2.0-beta+7 🚀", true)]
    [InlineData("1234567890123456789012345678901234567890", true)]
    [InlineData("12345678901234567890123456789012345678901", false)]
    [InlineData("1.0\n2.0", false)]
    [InlineData("1.0\t", true)] // trimmed away
    [InlineData("1.\t0", false)]
    [InlineData("1.0\u0000", false)]
    [InlineData("1.0\u202e0.2", false)]
    [InlineData("1.0\u2066", false)]
    [InlineData("1.0\u2028x", false)]
    public void A_version_is_one_line_of_plain_text(string? version, bool valid) =>
        Assert.Equal(valid, ReleaseDetails.IsValidVersion(version));

    [Theory]
    [InlineData("Line one\r\nLine two\twith a tab", true)]
    [InlineData("Emoji 👩‍💻 keep their joiners", true)]
    [InlineData("Bell \u0007", false)]
    [InlineData("Escape \u001b[31m", false)]
    [InlineData("Swap \u202e this", false)]
    public void Notes_are_plain_text_with_line_breaks(string notes, bool valid) =>
        Assert.Equal(valid, ReleaseDetails.IsValidNotes(notes));

    [Fact]
    public void Unpaired_surrogates_are_refused()
    {
        // Built at run time: an attribute's strings are stored as UTF-8, which has no unpaired surrogates.
        var high = new string('\ud800', 1);
        var low = new string('\udc00', 1);
        Assert.False(ReleaseDetails.IsValidVersion("1.0" + high + "a"));
        Assert.False(ReleaseDetails.IsValidVersion("1.0" + low));
        Assert.False(ReleaseDetails.IsValidNotes("Half " + low + high + " a pair"));
        Assert.True(ReleaseDetails.IsValidNotes("Whole " + high + low));
    }

    [Fact]
    public void Release_details_are_checked_before_anything_else()
    {
        var validator = new UpdateReleaseDetailsCommandValidator();
        UpdateReleaseDetailsCommand Command(string? version, string? notes) =>
            new("editor", Workspace, Guid.NewGuid(), Guid.NewGuid(), version, notes);

        Assert.Null(Validators.MessageOf(validator, Command("1.0", null)));
        Assert.Null(Validators.MessageOf(validator, Command(null, new string('n', ReleaseDetails.MaxNotes))));
        Assert.Null(Validators.MessageOf(validator, Command(null, new string('n', ReleaseDetails.MaxNotes) + "\n ")));
        Assert.Equal("Send a version or notes.", Validators.MessageOf(validator, Command(null, null)));
        Assert.Equal(UpdateReleaseDetailsCommandValidator.InvalidVersion,
            Validators.MessageOf(validator, Command("1\n2", "fine")));
        Assert.Equal(UpdateReleaseDetailsCommandValidator.InvalidNotes,
            Validators.MessageOf(validator, Command("1.0", new string('n', ReleaseDetails.MaxNotes + 1))));

        var upload = new UploadPackageCommand("editor", Workspace, Guid.NewGuid(), 1, "application/zip", Stream.Null, ReleaseSchema: 3);
        var uploads = new UploadPackageCommandValidator();
        Assert.Null(Validators.MessageOf(uploads, upload));
        Assert.Null(Validators.MessageOf(uploads, upload with { Version = "2.0" }));
        Assert.Equal(UpdateReleaseDetailsCommandValidator.InvalidVersion,
            Validators.MessageOf(uploads, upload with { Version = new string('v', 41) }));
    }
}
