using System.Data;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Tests.Application;

/// <summary>
/// What Studio changes of a title, its publication and its active version: access in the routes' order, the publishing rules,
/// the quota lock and the conflicts each route answers.
/// </summary>
public sealed class PublicationHandlersTests
{
    private const string Workspace = "ws_studio";
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeStudioWorks store = new();
    private readonly FakeWorks works = new();
    private readonly FakeReleases releases = new();
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly FakeMemberships memberships = new FakeMemberships()
        .With(Workspace, "editor", WorkspaceRole.Member).With(Workspace, "viewer", WorkspaceRole.Viewer);
    private readonly FakeEntitlements entitlements = new FakeEntitlements()
        .With(new PublishingEntitlement(Workspace, true, Now.AddDays(30)));
    private readonly FixedClock clock = new(Now);
    private readonly FakeWorkspaceDirectory directory = new();
    private readonly FakeMakers makers = new();

    /// <summary>A work in the studio whose access snapshot (validated release, hidden) is as given.</summary>
    private EditableWork Work(WorkAudience audience = WorkAudience.Private, bool validated = true,
        bool published = false, bool hidden = false)
    {
        var work = store.Add(new EditableWork(Workspace, audience)
        {
            IsPublished = published, IsHidden = hidden, ActiveReleaseId = Guid.NewGuid()
        });
        works.With(new WorkSnapshot(work.Id, Workspace, audience, published, validated, hidden, HasVersion: validated));
        return work;
    }

    private static string State(EditableWork work) => StateTokens.Of(work);

    private UpdateWorkCommandHandler Update() =>
        new(store, works, memberships, entitlements, directory, makers, unitOfWork, clock, ExampleLabels.Catalog);
    private SetPublicationCommandHandler Publication() =>
        new(store, works, memberships, entitlements, makers, unitOfWork, clock, ExampleLabels.Catalog);
    private ActivateReleaseCommandHandler Activation() =>
        new(store, releases, memberships, entitlements, unitOfWork, clock);

    [Fact]
    public async Task The_studio_leaves_out_labels_that_the_operator_removed_so_what_it_reads_can_be_sent_back()
    {
        var work = Work(WorkAudience.Public, published: true);
        work.Labels = ["genre:puzzle", "genre:gone"];
        var view = await new GetStudioWorkQueryHandler(store, works, memberships, ExampleLabels.Catalog)
            .Handle(new GetStudioWorkQuery("editor", Workspace, work.Id), CancellationToken.None);
        Assert.Equal(["genre:puzzle"], view.Value!.Labels);

        var saved = await Update().Handle(new UpdateWorkCommand("editor", Workspace, work.Id,
            WorkAudience.Public, view.Value.StateToken, view.Value.Labels), CancellationToken.None);
        Assert.Equal(StudioOutcome.Ok, saved.Outcome);
    }

    [Fact]
    public async Task The_studio_work_is_for_editors_of_its_own_workspace()
    {
        var work = Work(WorkAudience.Unlisted);
        (work.FileId, work.Download, work.Color) = (Guid.NewGuid(), true, "#ffb224");
        var handler = new GetStudioWorkQueryHandler(store, works, memberships, new CatalogOptions());
        async Task<StudioResult<StudioWorkView>> Read(string subject, string workspace, Guid id) =>
            await handler.Handle(new GetStudioWorkQuery(subject, workspace, id), CancellationToken.None);

        var view = (await Read("editor", Workspace, work.Id)).Value!;
        Assert.Equal((work.Id, work.FileId, "A game", WorkAudience.Unlisted, true, "#ffb224"),
            (view.Id, view.FileId, view.Title, view.Audience, view.Download, view.Color));
        Assert.Equal((false, true, 1, work.ActiveReleaseId, State(work)),
            (view.IsPublished, view.HasVersion, view.MetadataRevision, view.ActiveReleaseId, view.StateToken));
        Assert.Equal(StudioOutcome.NotFound, (await Read("viewer", Workspace, work.Id)).Outcome);
        Assert.Equal(StudioOutcome.NotFound, (await Read("editor", "ws_other", work.Id)).Outcome);
        Assert.Equal(StudioOutcome.NotFound, (await Read("editor", Workspace, Guid.NewGuid())).Outcome);
        Assert.Equal([false, false, false, false], store.Finds);
    }

    [Fact]
    public void A_change_names_an_audience_that_there_is_and_a_whole_price()
    {
        var validator = new UpdateWorkCommandValidator();
        var valid = new UpdateWorkCommand("editor", Workspace, Guid.NewGuid(), WorkAudience.Team, null);
        foreach (var request in new[]
                 {
                     valid, valid with { Audience = null }, valid with { Paid = true, Price = 500 }, valid with { Paid = false, Price = 0 }
                 })
            Assert.Null(Validators.MessageOf(validator, request));
        Assert.Equal("Choose who can open the title.", Validators.MessageOf(validator, valid with { Audience = (WorkAudience)9 }));
        foreach (var request in new[]
                 {
                     valid with { Paid = true }, valid with { Price = 500 }, valid with { Paid = true, Price = 0 },
                     valid with { Paid = false, Price = -1 }, valid with { Paid = true, Price = 1_000_000 }
                 })
            Assert.Equal("Enter a price.", Validators.MessageOf(validator, request));
    }

    [Fact]
    public async Task Labels_are_stored_in_the_operators_order_and_changing_them_is_a_new_revision()
    {
        var work = Work(WorkAudience.Public, published: true);
        var command = new UpdateWorkCommand("editor", Workspace, work.Id, WorkAudience.Public, State(work),
            ["multiplayer:false", "genre:word", "style:2d"]);

        var result = await Update().Handle(command, CancellationToken.None);

        Assert.Equal(["genre:word", "style:2d", "multiplayer:false"], result.Value!.Labels);
        Assert.Equal((2, true, Now), (work.MetadataRevision, work.IsPublished, work.UpdatedAt));
        Assert.Equal([SaveConflict.Concurrency], unitOfWork.Handled);
        command = command with { StateToken = result.Value.StateToken };
        // The same labels in another order, or none given, change nothing.
        await Update().Handle(command with { Labels = ["style:2d", "genre:word", "multiplayer:false"] }, CancellationToken.None);
        await Update().Handle(command with { Labels = null }, CancellationToken.None);
        Assert.Equal((2, 1), (work.MetadataRevision, unitOfWork.Saved));
        await Update().Handle(command with { Labels = [] }, CancellationToken.None);
        Assert.Equal(3, work.MetadataRevision);
        Assert.Empty(work.Labels);
    }

    [Fact]
    public async Task A_live_title_stays_live_when_it_opens_to_everyone()
    {
        var team = Work(WorkAudience.Team, published: true);
        var result = await Update().Handle(new UpdateWorkCommand("editor", Workspace, team.Id, WorkAudience.Public, State(team)),
            CancellationToken.None);
        Assert.Equal((WorkAudience.Public, true), (result.Value!.Audience, result.Value.IsPublished));
        Assert.Equal((clock.GetUtcNow(), clock.GetUtcNow()), (team.PublishedAt, team.FirstPublishedAt));
    }

    [Theory]
    [InlineData(WorkAudience.People, WorkAudience.Unlisted, true)]
    [InlineData(WorkAudience.Unlisted, WorkAudience.Public, true)]
    [InlineData(WorkAudience.Public, WorkAudience.Unlisted, false)]
    [InlineData(WorkAudience.Unlisted, WorkAudience.People, false)]
    public async Task Opening_a_live_title_to_more_people_needs_a_handle_and_closing_it_does_not(
        WorkAudience from, WorkAudience to, bool needsHandle)
    {
        var work = Work(from, published: true);
        makers.Refusal = new RuleException(409, "Choose a handle.");
        var change = new UpdateWorkCommand("editor", Workspace, work.Id, to, State(work));
        if (needsHandle)
        {
            await Assert.ThrowsAsync<RuleException>(() => Update().Handle(change, CancellationToken.None));
            Assert.Equal((from, true), (work.Audience, work.IsPublished));
            makers.Refusal = null;
        }
        var result = await Update().Handle(change, CancellationToken.None);
        Assert.Equal((to, true), (result.Value!.Audience, result.Value.IsPublished));
    }

    [Fact]
    public async Task Changing_a_public_work_to_private_takes_it_offline_even_after_switching_to_team()
    {
        directory.With(Workspace, "Moonlit", "Team");
        var work = Work(WorkAudience.Public, published: true);
        var details = new UpdateWorkCommand("editor", Workspace, work.Id, WorkAudience.Private, State(work));

        var hidden = await Update().Handle(details, CancellationToken.None);
        Assert.Equal(StudioOutcome.Ok, hidden.Outcome);
        Assert.Equal((WorkAudience.Private, false), (hidden.Value!.Audience, hidden.Value.IsPublished));
        Assert.False(work.IsPublished);

        var team = await Update().Handle(details with
            { Audience = WorkAudience.Team, StateToken = hidden.Value.StateToken }, CancellationToken.None);
        Assert.Equal(StudioOutcome.Ok, team.Outcome);
        Assert.Equal((WorkAudience.Team, false), (team.Value!.Audience, team.Value.IsPublished));
        Assert.False(work.IsPublished);
    }

    [Theory]
    [InlineData("Personal")]
    [InlineData(null)]
    public async Task A_team_audience_requires_a_confirmed_team_workspace(string? kind)
    {
        if (kind is not null)
            directory.With(Workspace, "Ada", kind);
        var work = Work();
        var details = new UpdateWorkCommand("editor", Workspace, work.Id, WorkAudience.Team, State(work));

        var result = await Update().Handle(details, CancellationToken.None);
        Assert.Equal(StudioOutcome.TeamRequired, result.Outcome);
        Assert.Equal(WorkAudience.Private, work.Audience);
        Assert.Equal(0, unitOfWork.Saved);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("  https://ko-fi.com/ada ", "https://ko-fi.com/ada")]
    [InlineData("https://Shop.Example.com", "https://shop.example.com/")]
    [InlineData("https://xn--80ak6aa92e.com/", "https://xn--80ak6aa92e.com/")]
    [InlineData("https://аррӏе.com/", "https://xn--80ak6aa92e.com/")]
    [InlineData("http://ko-fi.com/ada", null)]
    [InlineData("ko-fi.com/ada", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("https://ada:secret@ko-fi.com/", null)]
    [InlineData("https://ko-fi.com:8443/", null)]
    [InlineData("https://192.0.2.7/", null)]
    [InlineData("https://localhost/", null)]
    public void A_support_link_is_a_plain_https_address_of_a_public_host(string typed, string? stored) =>
        Assert.Equal(stored, SupportLink.Read(typed));

    [Fact]
    public async Task A_support_link_stays_until_it_is_taken_away()
    {
        var work = Work();
        var command = new UpdateWorkCommand("editor", Workspace, work.Id, WorkAudience.Private, State(work),
            SupportUrl: " https://ko-fi.com/ada ");
        var saved = await Update().Handle(command, CancellationToken.None);
        Assert.Equal(("https://ko-fi.com/ada", 2), (saved.Value!.SupportUrl, saved.Value.MetadataRevision));

        // Leaving it out keeps it; empty takes it away.
        command = command with { Labels = ["genre:word"], SupportUrl = null, StateToken = saved.Value.StateToken };
        saved = await Update().Handle(command, CancellationToken.None);
        Assert.Equal("https://ko-fi.com/ada", saved.Value!.SupportUrl);
        command = command with { SupportUrl = "", StateToken = saved.Value.StateToken };
        Assert.Equal("", (await Update().Handle(command, CancellationToken.None)).Value!.SupportUrl);

        var refused = new UpdateWorkCommandValidator().Validate(command with { SupportUrl = "http://ko-fi.com" });
        Assert.Contains("https", Assert.Single(refused.Errors).ErrorMessage);
    }

    [Fact]
    public async Task A_title_can_be_downloaded_once_its_maker_allows_it_unless_it_is_for_sale()
    {
        var work = Work(WorkAudience.Public, published: true);
        Task<StudioResult<StudioWorkView>> Set(bool? download) => Update().Handle(new UpdateWorkCommand("editor", Workspace, work.Id,
            null, State(work), Download: download), CancellationToken.None);

        Assert.True((await Set(true)).Value!.Download);
        Assert.True((await Set(null)).Value!.Download);
        Assert.Equal((2, WorkAudience.Public, true), (work.MetadataRevision, work.Audience, work.IsPublished));
        Assert.False((await Set(false)).Value!.Download);

        work.CreatorSale = true;
        Assert.Contains("for sale", (await Assert.ThrowsAsync<RuleException>(() => Set(true))).Message);
        Assert.False(work.Download);
    }

    [Fact]
    public async Task Moving_a_team_work_to_people_keeps_it_published_and_an_unchanged_work_is_not_written()
    {
        var work = Work(WorkAudience.Team, published: true);
        await Update().Handle(new UpdateWorkCommand("editor", Workspace, work.Id, WorkAudience.People, State(work)),
            CancellationToken.None);
        Assert.True(work.IsPublished);
        Assert.Equal(2, work.MetadataRevision);

        await Update().Handle(new UpdateWorkCommand("editor", Workspace, work.Id, WorkAudience.People, State(work)),
            CancellationToken.None);
        Assert.Equal(2, work.MetadataRevision);
        Assert.Equal(1, unitOfWork.Saved);
    }

    [Fact]
    public async Task Editing_needs_a_publishing_editor_and_a_concurrent_change_is_a_conflict()
    {
        var work = Work();
        var command = new UpdateWorkCommand("editor", Workspace, work.Id, WorkAudience.Unlisted, State(work));

        Assert.Equal(StudioOutcome.NotFound, (await Update().Handle(command with { Subject = "stranger" },
            CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.Forbidden, (await Update().Handle(command with { Subject = "viewer" },
            CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.NotFound, (await Update().Handle(command with { WorkspaceId = "ws_other" },
            CancellationToken.None)).Outcome);
        work.IsHidden = true;
        Assert.Equal(StudioOutcome.Hidden, (await Update().Handle(command, CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.Forbidden, (await Update().Handle(command with { Subject = "viewer" },
            CancellationToken.None)).Outcome);
        work.IsHidden = false;
        entitlements.With(new PublishingEntitlement(Workspace, true, Now));
        Assert.Equal(StudioOutcome.PublisherOffline, (await Update().Handle(command, CancellationToken.None)).Outcome);
        Assert.Equal((WorkAudience.Private, 1), (work.Audience, work.MetadataRevision));

        entitlements.With(new PublishingEntitlement(Workspace, true, Now.AddDays(1)));
        unitOfWork.Saves.Enqueue(new SaveResult(SaveConflict.Concurrency));
        Assert.Equal(StudioOutcome.Conflict, (await Update().Handle(command, CancellationToken.None)).Outcome);
    }

    [Fact]
    public void A_publication_request_needs_a_body()
    {
        var validator = new SetPublicationCommandValidator();
        Assert.Null(Validators.MessageOf(validator, new SetPublicationCommand("editor", Workspace, Guid.NewGuid(), false)));
        Assert.Equal("Say whether the title should be published.",
            Validators.MessageOf(validator, new SetPublicationCommand("editor", Workspace, Guid.NewGuid(), null)));
    }

    /// <summary>What another editor, a moderator or the plan can do to a title after somebody read it.</summary>
    public static TheoryData<string> Changes => ["audience", "version", "published", "hidden", "later"];

    [Theory, MemberData(nameof(Changes))]
    public async Task Any_change_makes_the_state_that_somebody_read_old(string change)
    {
        var work = Work(WorkAudience.Unlisted, published: change == "published");
        var release = new EditableRelease(work.Id);
        releases.Releases.Add(release);
        var read = State(work);
        switch (change)
        {
            case "audience":
                await Update().Handle(new UpdateWorkCommand("editor", Workspace, work.Id, WorkAudience.Public, read), default);
                break;
            case "version":
                await Activation().Handle(new ActivateReleaseCommand("editor", Workspace, work.Id, release.Id, read), default);
                break;
            case "published":
                await Publication().Handle(new SetPublicationCommand("editor", Workspace, work.Id, false, read), default);
                break;
            case "hidden": work.IsHidden = true; break;
            default: work.UpdatedAt = work.UpdatedAt.AddMicroseconds(1); break;
        }
        var (saved, before) = (unitOfWork.Saved, (work.Audience, work.ActiveReleaseId, work.IsPublished));

        Assert.Equal(StudioOutcome.Conflict, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, work.Id, true, read), CancellationToken.None)).Outcome);
        // Taking it offline needs no token, but one that is given has to be the current one.
        Assert.Equal(StudioOutcome.Conflict, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, work.Id, false, read), CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.Conflict, (await Activation().Handle(
            new ActivateReleaseCommand("editor", Workspace, work.Id, release.Id, read), CancellationToken.None)).Outcome);
        if (change != "hidden")
            Assert.Equal(StudioOutcome.Conflict, (await Update().Handle(
                new UpdateWorkCommand("editor", Workspace, work.Id, WorkAudience.People, read), CancellationToken.None)).Outcome);
        Assert.Equal((saved, before), (unitOfWork.Saved, (work.Audience, work.ActiveReleaseId, work.IsPublished)));
    }

    [Fact]
    public async Task Publishing_and_changing_a_title_need_its_state_and_taking_it_offline_does_not()
    {
        var work = Work(WorkAudience.Public);
        // PostgreSQL keeps no more than microseconds.
        work.UpdatedAt = Now.AddTicks(9);
        var read = State(work);
        work.UpdatedAt = Now;
        Assert.Equal(read, State(work));
        Assert.NotEqual(read, State(new(Workspace, WorkAudience.Public) { UpdatedAt = Now, ActiveReleaseId = work.ActiveReleaseId }));

        foreach (var token in new[] { null, "", "0" })
        {
            Assert.Equal(StudioOutcome.Conflict, (await Publication().Handle(
                new SetPublicationCommand("editor", Workspace, work.Id, true, token), CancellationToken.None)).Outcome);
            Assert.Equal(StudioOutcome.Conflict, (await Update().Handle(
                new UpdateWorkCommand("editor", Workspace, work.Id, WorkAudience.Team, token), CancellationToken.None)).Outcome);
        }
        // An API key always needs it.
        Assert.Equal(StudioOutcome.Conflict, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, work.Id, false, ByKey: true), CancellationToken.None)).Outcome);
        Assert.Equal(0, unitOfWork.Saved);
        Assert.Equal(StudioOutcome.Ok, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, work.Id, false), CancellationToken.None)).Outcome);
    }

    [Theory]
    [InlineData(WorkAudience.People, true)]
    [InlineData(WorkAudience.Team, true)]
    [InlineData(WorkAudience.Unlisted, true)]
    [InlineData(WorkAudience.Public, false)]
    public async Task A_title_that_does_not_say_who_it_is_for_can_be_everything_but_public(WorkAudience audience, bool allowed)
    {
        directory.With(Workspace, "Moonlit", "Team");
        var expected = allowed ? StudioOutcome.Ok : StudioOutcome.AudienceUnknown;
        var unsaid = new ContentRating(ContentRating.NotSaid, []);

        // It is published with this audience,
        var work = Work(audience);
        work.Content = unsaid;
        Assert.Equal(expected, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, work.Id, true, State(work)), CancellationToken.None)).Outcome);
        Assert.Equal(allowed, work.IsPublished);

        // gets it while it is live,
        var live = Work(WorkAudience.People, published: true);
        live.Content = unsaid;
        Assert.Equal(expected, (await Update().Handle(
            new UpdateWorkCommand("editor", Workspace, live.Id, audience, State(live)), CancellationToken.None)).Outcome);
        Assert.Equal(allowed ? audience : WorkAudience.People, live.Audience);

        // or is live with it and gets a version that doesn't say.
        var said = Work(audience, published: true);
        var before = said.ActiveReleaseId;
        var release = new EditableRelease(said.Id) { Contents = TestVersions.Says("Unsaid") with { Content = unsaid } };
        releases.Releases.Add(release);
        Assert.Equal(expected, (await Activation().Handle(
            new ActivateReleaseCommand("editor", Workspace, said.Id, release.Id), CancellationToken.None)).Outcome);
        Assert.Equal(allowed ? (release.Id, "Unsaid") : (before, "A game"), (said.ActiveReleaseId, said.Title));
    }

    [Fact]
    public async Task Publishing_requires_an_audience_a_validated_release_and_not_hidden()
    {
        async Task<StudioOutcome> Publish(EditableWork work) =>
            (await Publication().Handle(new SetPublicationCommand("editor", Workspace, work.Id, true, State(work)),
                CancellationToken.None)).Outcome;

        Assert.Equal(StudioOutcome.AudienceRequired, await Publish(Work()));
        Assert.Equal(StudioOutcome.ReleaseRequired, await Publish(Work(WorkAudience.Team, validated: false)));
        Assert.Equal(StudioOutcome.Hidden, await Publish(Work(WorkAudience.Team, hidden: true)));
        Assert.Equal(StudioOutcome.ReleaseRequired, await Publish(Work(WorkAudience.Public, validated: false)));
        Assert.Equal(0, unitOfWork.Saved);

        var ready = Work(WorkAudience.Public);
        Assert.Equal(StudioOutcome.Ok, await Publish(ready));
        Assert.True(ready.IsPublished);
        Assert.Equal(Now, ready.PublishedAt);
        Assert.Equal(Now, ready.UpdatedAt);
        // Without a published_games limit, nothing is counted under the quota lock.
        Assert.Empty(unitOfWork.Transactions);
        Assert.Empty(store.QuotaLocks);
    }

    [Fact]
    public async Task Only_editors_change_publication_and_publishing_needs_the_workspace_right()
    {
        var work = Work(WorkAudience.Team);
        Assert.Equal(StudioOutcome.NotFound, (await Publication().Handle(
            new SetPublicationCommand("viewer", Workspace, work.Id, false), CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.NotFound, (await Publication().Handle(
            new SetPublicationCommand("stranger", Workspace, work.Id, true), CancellationToken.None)).Outcome);
        Assert.Equal(0, entitlements.Reads);

        entitlements.With(new PublishingEntitlement(Workspace, false, Now.AddDays(1)));
        Assert.Equal(StudioOutcome.PublisherOffline, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, work.Id, true, State(work)), CancellationToken.None)).Outcome);
        // Unpublishing needs no publishing right.
        work.IsPublished = true;
        Assert.Equal(StudioOutcome.Ok, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, work.Id, false), CancellationToken.None)).Outcome);
        Assert.False(work.IsPublished);
        Assert.Equal(1, entitlements.Reads);
    }

    [Fact]
    public async Task The_published_works_limit_is_counted_under_the_workspace_quota_lock()
    {
        entitlements.With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
            Limits: new Dictionary<string, int?> { ["published_games"] = 2 }));
        var work = Work(WorkAudience.Team);
        store.Published = 2;

        var full = await Publication().Handle(new SetPublicationCommand("editor", Workspace, work.Id, true, State(work)),
            CancellationToken.None);

        Assert.Equal(StudioOutcome.PublishedWorkLimit, full.Outcome);
        Assert.False(work.IsPublished);
        Assert.Equal([IsolationLevel.ReadCommitted], unitOfWork.Transactions);
        Assert.Equal([Workspace], store.QuotaLocks);
        Assert.Equal(0, unitOfWork.Committed);

        store.Published = 1;
        Assert.Equal(StudioOutcome.Ok, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, work.Id, true, State(work)), CancellationToken.None)).Outcome);
        Assert.Equal(1, unitOfWork.Committed);

        // Already published: nothing new counts against the limit.
        Assert.Equal(StudioOutcome.Ok, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, work.Id, true, State(work)), CancellationToken.None)).Outcome);
        Assert.Equal(2, unitOfWork.Transactions.Count);
    }

    [Fact]
    public async Task A_concurrent_change_or_publication_is_a_conflict_of_its_own()
    {
        entitlements.With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
            Limits: new Dictionary<string, int?> { ["published_games"] = 5 }));
        var work = Work(WorkAudience.Team);
        var publish = new SetPublicationCommand("editor", Workspace, work.Id, true, State(work));
        // Each request reads the row afresh; here the same object stands in for it.
        void ReadAgain() => (work.IsPublished, work.UpdatedAt) = (false, default);

        unitOfWork.Saves.Enqueue(new SaveResult(SaveConflict.Concurrency));
        Assert.Equal(StudioOutcome.Conflict, (await Publication().Handle(publish, CancellationToken.None)).Outcome);
        ReadAgain();
        unitOfWork.Saves.Enqueue(new SaveResult(SaveConflict.SerializationFailure));
        Assert.Equal(StudioOutcome.PublicationConflict,
            (await Publication().Handle(publish, CancellationToken.None)).Outcome);
        ReadAgain();
        unitOfWork.Commits.Enqueue(new SaveResult(SaveConflict.SerializationFailure));
        Assert.Equal(StudioOutcome.PublicationConflict,
            (await Publication().Handle(publish, CancellationToken.None)).Outcome);
        Assert.All(unitOfWork.Handled, handled =>
            Assert.Equal(SaveConflict.Concurrency | SaveConflict.SerializationFailure, handled));
    }

    [Fact]
    public void Activating_needs_a_release()
    {
        var validator = new ActivateReleaseCommandValidator();
        var problem = "Choose a version.";
        Assert.Null(Validators.MessageOf(validator, new ActivateReleaseCommand("editor", Workspace, Guid.NewGuid(),
            Guid.NewGuid())));
        Assert.Equal(problem, Validators.MessageOf(validator, new ActivateReleaseCommand("editor", Workspace,
            Guid.NewGuid(), null)));
        Assert.Equal(problem, Validators.MessageOf(validator, new ActivateReleaseCommand("editor", Workspace,
            Guid.NewGuid(), Guid.Empty)));
    }

    [Fact]
    public async Task A_validated_release_becomes_active_and_the_retention_clock_moves()
    {
        var work = Work(WorkAudience.Team);
        var previous = work.ActiveReleaseId;
        var release = new EditableRelease(work.Id);
        releases.Releases.Add(release);

        var result = await Activation().Handle(new ActivateReleaseCommand("editor", Workspace, work.Id, release.Id),
            CancellationToken.None);

        Assert.Equal(new ActiveReleaseView(work.Id, release.Id, false, false), result.Value);
        Assert.Equal(release.Id, work.ActiveReleaseId);
        // In one transaction: the release claimed before the work's row is written, the previous one's clock started.
        Assert.Equal([(work.Id, release.Id)], releases.Claims);
        Assert.Equal([(previous!.Value, Now)], releases.Deactivations);
        Assert.Equal([IsolationLevel.ReadCommitted], unitOfWork.Transactions);
        Assert.Equal((1, 1), (unitOfWork.Saved, unitOfWork.Committed));

        // The same release again: saved, but no clock starts.
        await Activation().Handle(new ActivateReleaseCommand("editor", Workspace, work.Id, release.Id),
            CancellationToken.None);
        Assert.Single(releases.Deactivations);
    }

    [Fact]
    public async Task The_page_says_what_the_active_version_says_and_its_previews_go_live()
    {
        var work = Work(WorkAudience.Public, published: true);
        var release = new EditableRelease(work.Id)
        {
            Contents = TestVersions.Says("Night boat", "2.0.0") with
            {
                Color = "#123456", Content = new(ContentRating.ForAdults, ["Violence"]),
                Previews = [TestVersions.Challenge(), TestVersions.Excerpt()]
            }
        };
        releases.Releases.Add(release);

        var result = await Activation().Handle(new ActivateReleaseCommand("editor", Workspace, work.Id, release.Id, State(work)),
            CancellationToken.None);

        Assert.Equal(new ActiveReleaseView(work.Id, release.Id, true, false), result.Value);
        Assert.Equal(("Night boat", "A test game.", "#123456", ContentRating.ForAdults, 2),
            (work.Title, work.Description, work.Color, work.Content.Audience, work.MetadataRevision));
        var (shown, previews) = Assert.Single(releases.Shown);
        Assert.Equal(release.Id, shown);
        Assert.Equal(["five", "sample"], previews);
    }

    [Fact]
    public async Task A_release_the_retention_policy_removed_meanwhile_is_not_found_and_nothing_changes()
    {
        var work = Work(WorkAudience.Team);
        var previous = work.ActiveReleaseId;
        var release = new EditableRelease(work.Id);
        releases.Releases.Add(release);
        releases.ClaimsFail = true;

        var result = await Activation().Handle(new ActivateReleaseCommand("editor", Workspace, work.Id, release.Id),
            CancellationToken.None);

        Assert.Equal(StudioOutcome.ReleaseNotFound, result.Outcome);
        Assert.Equal(previous, work.ActiveReleaseId);
        Assert.Equal((0, 0), (unitOfWork.Saved, unitOfWork.Committed));
        Assert.Empty(releases.Deactivations);
        Assert.Empty(releases.Shown);
    }

    [Fact]
    public async Task Activation_checks_access_then_hiding_and_release_validation()
    {
        var work = Work(WorkAudience.Public, hidden: true);
        var release = new EditableRelease(work.Id);
        var invalid = new EditableRelease(work.Id, validated: false);
        releases.Releases.AddRange([release, invalid]);
        Task<StudioResult<ActiveReleaseView>> Activate(string? subject, Guid releaseId) =>
            Activation().Handle(new ActivateReleaseCommand(subject, Workspace, work.Id, releaseId), CancellationToken.None);

        Assert.Equal(StudioOutcome.NotFound, (await Activate(null, release.Id)).Outcome);
        Assert.Equal(StudioOutcome.NotFound, (await Activate("stranger", release.Id)).Outcome);
        Assert.Equal(StudioOutcome.Forbidden, (await Activate("viewer", release.Id)).Outcome);
        Assert.Equal(StudioOutcome.Hidden, (await Activate("editor", Guid.NewGuid())).Outcome);
        work.IsHidden = false;
        Assert.Equal(StudioOutcome.ReleaseNotFound, (await Activate("editor", Guid.NewGuid())).Outcome);
        Assert.Equal(StudioOutcome.ReleaseNotFound, (await Activate("editor", invalid.Id)).Outcome);
        Assert.Equal(0, unitOfWork.Saved);
        var activated = await Activate("editor", release.Id);
        Assert.Equal(StudioOutcome.Ok, activated.Outcome);
        Assert.False(activated.Value!.IsPublished);

        unitOfWork.Saves.Enqueue(new SaveResult(SaveConflict.Concurrency));
        Assert.Equal(StudioOutcome.Conflict, (await Activate("editor", release.Id)).Outcome);
    }

    private sealed class FakeRetirement : IWorkRetirement
    {
        public List<(Guid, DateTimeOffset)> Retired { get; } = [];
        public bool AlreadyRetired { get; set; }

        public Task<bool> RetireAsync(Guid workId, DateTimeOffset now, CancellationToken ct = default)
        {
            if (AlreadyRetired) return Task.FromResult(false);
            Retired.Add((workId, now));
            return Task.FromResult(true);
        }
    }

    [Fact]
    public async Task Only_an_owner_or_admin_deletes_a_work_that_isnt_hidden_by_typing_its_slug()
    {
        memberships.With(Workspace, "owner", WorkspaceRole.Owner).With(Workspace, "admin", WorkspaceRole.Admin)
            .With("ws_other", "owner", WorkspaceRole.Owner);
        var work = Work();
        var hidden = Work(hidden: true);
        var retirement = new FakeRetirement();
        var handler = new DeleteWorkCommandHandler(memberships, store, retirement, clock);
        Task<WorkDeletionOutcome> Delete(string? subject, Guid id, string? confirm, string workspace = Workspace) =>
            handler.Handle(new DeleteWorkCommand(subject, workspace, id, confirm), CancellationToken.None);

        Assert.Equal(WorkDeletionOutcome.NotFound, await Delete(null, work.Id, "a-game"));
        Assert.Equal(WorkDeletionOutcome.NotFound, await Delete("stranger", work.Id, "a-game"));
        Assert.Equal(WorkDeletionOutcome.NotFound, await Delete("viewer", work.Id, "a-game"));
        Assert.Equal(WorkDeletionOutcome.NotFound, await Delete("owner", work.Id, "a-game", "ws_other"));
        Assert.Equal(WorkDeletionOutcome.NotFound, await Delete("owner", Guid.NewGuid(), "a-game"));
        Assert.Equal(WorkDeletionOutcome.RoleNotAllowed, await Delete("editor", work.Id, "a-game"));
        Assert.Equal(WorkDeletionOutcome.Hidden, await Delete("owner", hidden.Id, "a-game"));
        Assert.Equal(WorkDeletionOutcome.ConfirmationMismatch, await Delete("admin", work.Id, null));
        Assert.Equal(WorkDeletionOutcome.ConfirmationMismatch, await Delete("admin", work.Id, "A-Game"));
        Assert.Empty(retirement.Retired);

        Assert.Equal(WorkDeletionOutcome.Deleted, await Delete("admin", work.Id, " a-game "));
        Assert.Equal([(work.Id, Now)], retirement.Retired);
        // Retired concurrently by another request: not found.
        retirement.AlreadyRetired = true;
        Assert.Equal(WorkDeletionOutcome.NotFound, await Delete("owner", work.Id, "a-game"));
        // No publishing right needed: a workspace whose plan ended can still take its works down.
        Assert.Equal(0, entitlements.Reads);
    }
}
