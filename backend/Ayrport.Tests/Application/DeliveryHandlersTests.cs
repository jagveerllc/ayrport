using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Ayrport.Application.Plays;
using Ayrport.Application.Previews;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Application;

/// <summary>How a work is started, whole or at a chapter or a preview, and how each of its files is checked and counted.</summary>
public sealed class DeliveryHandlersTests
{
    private const string Workspace = "ws_studio";
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeDelivery delivery = new();
    private readonly FakeUsage usage = new();
    private readonly FakeMeter meter = new();
    private readonly FakeLaunches launches = new();
    private readonly FakeStudioWorks store = new();
    private readonly FakeReleases releases = new();
    private readonly FakePreviews previews = new();
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly FakeWorks works = new();
    private readonly FakeMemberships memberships = new FakeMemberships().With(Workspace, "editor", WorkspaceRole.Member);
    private readonly FakeEntitlements entitlements = new FakeEntitlements()
        .With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
            Limits: new Dictionary<string, int?> { ["monthly_delivery_mb"] = 50 }));
    private readonly FixedClock clock = new(Now);

    private WorkReadService Access() => new(works, new FakeGrants(), entitlements, memberships, new FakeMakers(), clock, usage);

    /// <summary>A published public work with an active release, as players' access and the studio's row see it.</summary>
    private EditableWork PlayableWork(bool published = true, WorkContents? says = null, bool sold = false)
    {
        var work = store.Add(new EditableWork(Workspace, WorkAudience.Public)
        {
            IsPublished = published, ActiveReleaseId = Guid.NewGuid(), MetadataRevision = 2
        });
        releases.Releases.Add(new EditableRelease(work.Id) { Id = work.ActiveReleaseId!.Value, Contents = says ?? TestVersions.Says() });
        works.With(new WorkDetails(new WorkSnapshot(work.Id, Workspace, WorkAudience.Public, published, true, false),
            "a-game", "A game", "",
            new(ContentRating.ForEveryone, [])) { Binding = sold ? new(work.Id, null, "product", Sale: true, Tips: false) : null });
        return work;
    }

    private LaunchWorkCommandHandler Launch() =>
        new(delivery, Access(), store, releases, launches, previews, unitOfWork, meter, clock);

    private Task<DeliveryResult<IssuedLaunch>> LaunchAsync(LaunchWorkCommand command) => Launch().Handle(command, CancellationToken.None);

    private async Task<DeliveryOutcome> RedeemAsync(LaunchRow launch) =>
        (await Redeem().Handle(new RedeemLaunchCommand(new LaunchTicket(launch, Now)), CancellationToken.None)).Outcome;

    private readonly FakePlays plays = new();
    private RedeemLaunchCommandHandler Redeem() =>
        new(Access(), store, releases, launches, previews, plays);
    private FindWorkFileSessionQueryHandler FileSessions() => new(delivery, launches, clock);
    private GetWorkFileQueryHandler Files() => new(delivery, Access(), launches, previews);

    /// <summary>A file request as the endpoint makes it: the session first, then the file.</summary>
    private async Task<DeliveryResult<WorkFileGrant>> FileAsync(Guid? launchId, string? path, string? session)
    {
        var found = await FileSessions().Handle(new FindWorkFileSessionQuery(launchId, path, session),
            CancellationToken.None);
        if (found.Outcome != DeliveryOutcome.Ok)
            return found.Outcome;
        return await Files().Handle(new GetWorkFileQuery(found.Value!), CancellationToken.None);
    }

    [Fact]
    public async Task A_launch_is_a_one_use_one_minute_ticket_for_the_active_release()
    {
        var work = PlayableWork();

        var result = await LaunchAsync(new("player", work.Id));

        Assert.Equal(DeliveryOutcome.Ok, result.Outcome);
        var issued = result.Value!;
        var release = work.ActiveReleaseId!.Value;
        Assert.Equal(new NewLaunch(new LaunchRow(issued.LaunchId, work.Id, release, "player", Test: false),
            LaunchTokens.Hash(issued.Ticket), Now.AddMinutes(1), ShownAt: Now), Assert.Single(launches.Added));
        Assert.Matches("^[A-Za-z0-9_-]{43}$", issued.Ticket);
        Assert.Equal((release, Now.AddMinutes(1), "index.html", true), (issued.ReleaseId, issued.ExpiresAt, issued.Entry, issued.CanSave));
        Assert.Equal(1, unitOfWork.Saved);

        Assert.False((await LaunchAsync(new(null, work.Id))).Value!.CanSave);
    }

    private static WorkContents Parts() => TestVersions.Says() with
    {
        Chapters = [new("one", "One", "index.html#one"), new("two", "Two", "two.html")], Boards = [new("best", "Best", "higher", "number")],
        Achievements = [new("gold", "Gold", "", Hidden: true)],
        Previews = [TestVersions.Challenge() with { Files = ["five/index.html", "five/a.js"] },
                TestVersions.Excerpt() with { ContinueAt = "two", Files = null }]
    };

    [Fact]
    public async Task A_start_opens_a_chapter_or_a_preview_by_its_name_and_a_preview_has_no_progress()
    {
        var work = PlayableWork(says: Parts());
        previews.Shown.UnionWith([(work.Id, "five"), (work.Id, "sample")]);

        var chapter = (await LaunchAsync(new("player", work.Id, Chapter: "two"))).Value!;
        Assert.Equal(("two.html", "two", true), (chapter.Entry, chapter.Chapter, chapter.CanSave));
        Assert.Equal(["one", "two"], chapter.Contents.Chapters!.Select(one => one.Id));
        // A link from an earlier version can name a chapter that isn't there any more.
        var start = (await LaunchAsync(new("player", work.Id, Chapter: "five"))).Value!;
        Assert.Equal(("index.html", null), (start.Entry, start.Chapter));
        Assert.Equal(("best", "gold"), (Assert.Single(chapter.Contents.Boards!).Id, Assert.Single(chapter.Contents.Achievements!).Id));

        var preview = (await LaunchAsync(new("player", work.Id, Preview: "five", Ahead: true))).Value!;
        Assert.Equal(("five/index.html", null, false), (preview.Entry, preview.Chapter, preview.CanSave));
        Assert.Equal(new LaunchedPreview("five", "challenge", "Five", "Tap five stars", 10, null), preview.Preview);
        Assert.True(preview.Contents is { Chapters: null, Boards: null, Achievements: null });
        var added = launches.Added[^1];
        Assert.Equal(("five", null), (added.Launch.Preview, added.ShownAt));
        Assert.Equal(["five/index.html", "five/a.js"], added.Launch.Files!);
        Assert.Equal((preview.ReleaseId, 2), launches.Sizes[^1]);

        Assert.Equal("two", (await LaunchAsync(new("player", work.Id, Preview: "sample"))).Value!.Preview!.ContinueAt);
        Assert.Null(launches.Added[^1].Launch.Files);

        // Names that the version doesn't have, and a preview that its maker turned off, which only a test still opens.
        previews.Shown.Remove((work.Id, "five"));
        foreach (var command in new LaunchWorkCommand[]
        {
            new("player", work.Id, Preview: "two"), new("player", work.Id, Preview: "five"),
            new("player", work.Id, Preview: "five", Test: true)
        })
            Assert.Equal(DeliveryOutcome.NotFound, (await LaunchAsync(command)).Outcome);
        Assert.Equal(DeliveryOutcome.Ok, (await LaunchAsync(new("editor", work.Id, Preview: "five", Test: true))).Outcome);
    }

    [Theory]
    [InlineData(DeliveryOutcome.PurchaseRequired, null, "one", false)]
    [InlineData(DeliveryOutcome.PurchaseRequired, null, null, false)]
    [InlineData(DeliveryOutcome.NotFound, "five", null, false)]
    [InlineData(DeliveryOutcome.NotFound, "sample", null, false)]
    [InlineData(DeliveryOutcome.Ok, "sample", null, true)]
    public async Task A_title_for_sale_opens_no_preview_while_nothing_can_check_it_except_for_its_maker(DeliveryOutcome expected, string? preview,
        string? chapter, bool test)
    {
        var work = PlayableWork(says: Parts(), sold: true);
        previews.Shown.UnionWith([(work.Id, "five"), (work.Id, "sample")]);
        var result = await LaunchAsync(new(test ? "editor" : "player", work.Id, chapter, preview, test));
        Assert.Equal(expected, result.Outcome);
        Assert.Equal(expected == DeliveryOutcome.Ok ? 1 : 0, launches.Added.Count);
    }

    [Fact]
    public void A_start_is_of_one_thing_and_only_a_test_chooses_its_version()
    {
        var validator = new LaunchWorkCommandValidator();
        LaunchWorkCommand start = new("player", Guid.NewGuid());
        foreach (var fine in new[] { start, start with { Test = true, ReleaseId = Guid.NewGuid() },
                start with { Preview = "five", Ahead = true } })
            Assert.Null(Validators.MessageOf(validator, fine));
        Assert.Equal("Open a chapter or a preview, not both.",
            Validators.MessageOf(validator, start with { Chapter = "one", Preview = "five" }));
        Assert.Equal("Only a test can open a version that you choose.",
            Validators.MessageOf(validator, start with { ReleaseId = Guid.NewGuid() }));
        Assert.Equal("Only a preview can be loaded ahead.", Validators.MessageOf(validator, start with { Ahead = true }));
    }

    [Fact]
    public async Task A_launch_needs_delivery_access_the_allowance_and_an_active_release()
    {
        var work = PlayableWork();
        var draft = PlayableWork(published: false);

        delivery.Enabled = false;
        Assert.Equal(DeliveryOutcome.Unavailable, (await LaunchAsync(new("player", work.Id))).Outcome);
        Assert.Equal(0, works.Reads);
        delivery.Enabled = true;

        Assert.Equal(DeliveryOutcome.NotFound, (await LaunchAsync(new("player", draft.Id))).Outcome);
        Assert.Equal(DeliveryOutcome.NotFound, (await LaunchAsync(new("player", Guid.NewGuid()))).Outcome);
        // Its editors try a draft.
        Assert.Equal(DeliveryOutcome.Ok, (await LaunchAsync(new("editor", draft.Id, Test: true))).Outcome);
        Assert.True(Assert.Single(launches.Added).Launch.Test);

        usage.Bytes = 50L * 1024 * 1024;
        Assert.Equal(DeliveryOutcome.DownloadLimit, (await LaunchAsync(new("player", work.Id))).Outcome);
        // The workspace's own people go on to twice the limit.
        Assert.Equal(DeliveryOutcome.Ok, (await LaunchAsync(new("editor", draft.Id, Test: true))).Outcome);
        usage.Bytes *= 2;
        Assert.Equal(DeliveryOutcome.DownloadLimit, (await LaunchAsync(new("editor", draft.Id, Test: true))).Outcome);
        usage.Bytes = 0;

        work.ActiveReleaseId = null;
        Assert.Equal(DeliveryOutcome.NotFound, (await LaunchAsync(new("player", work.Id))).Outcome);
        Assert.Equal(2, launches.Added.Count);
    }

    [Fact]
    public void A_ticket_is_32_to_128_characters_on_a_launch_host()
    {
        var validator = new FindLaunchTicketQueryValidator();
        var problem = "This launch link isn't valid. Open it again.";
        Assert.Null(Validators.MessageOf(validator, new FindLaunchTicketQuery(Guid.NewGuid(), new string('t', 32))));
        Assert.Null(Validators.MessageOf(validator, new FindLaunchTicketQuery(Guid.NewGuid(), new string('t', 128))));
        foreach (var ticket in new[] { null, "", new string('t', 31), new string('t', 129) })
        {
            Assert.Equal(problem, Validators.MessageOf(validator, new FindLaunchTicketQuery(Guid.NewGuid(), ticket)));
            // Any other host has no such route: 404, whatever it is sent.
            Assert.Null(Validators.MessageOf(validator, new FindLaunchTicketQuery(null, ticket)));
        }
    }

    [Fact]
    public async Task A_ticket_is_found_by_its_hash_for_its_own_launch_now()
    {
        var launch = new LaunchRow(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "player", false);
        launches.ByTicket = launch;
        var handler = new FindLaunchTicketQueryHandler(launches, clock);
        var ticket = new string('t', 43);

        var found = await handler.Handle(new FindLaunchTicketQuery(launch.Id, ticket), CancellationToken.None);

        Assert.Equal(new LaunchTicket(launch, Now), found.Value);
        Assert.Equal([(launch.Id, LaunchTokens.Hash(ticket), Now)], launches.TicketLookups);
        launches.ByTicket = null;
        Assert.Equal(DeliveryOutcome.LaunchExpired, (await handler.Handle(new FindLaunchTicketQuery(launch.Id, ticket),
            CancellationToken.None)).Outcome);
        Assert.Equal(DeliveryOutcome.NotFound, (await handler.Handle(new FindLaunchTicketQuery(null, ticket),
            CancellationToken.None)).Outcome);
        Assert.Equal(2, launches.TicketLookups.Count);
    }

    [Fact]
    public async Task A_players_ticket_redeems_once_for_two_hours_while_access_and_the_release_hold()
    {
        var work = PlayableWork();
        var launch = new LaunchRow(Guid.NewGuid(), work.Id, work.ActiveReleaseId!.Value, "player", false);

        var redeemed = await Redeem().Handle(new RedeemLaunchCommand(new LaunchTicket(launch, Now)), CancellationToken.None);

        var (id, hash, at, expires) = Assert.Single(launches.Redeemed);
        Assert.Equal((launch.Id, LaunchTokens.Hash(redeemed.Value!.Token), Now, Now.AddHours(2)), (id, hash, at, expires));
        Assert.Equal(Now.AddHours(2), redeemed.Value.ExpiresAt);

        launches.Redeems = false;
        Assert.Equal(DeliveryOutcome.LaunchExpired, await RedeemAsync(launch));
        launches.Redeems = true;
        work.ActiveReleaseId = Guid.NewGuid();
        Assert.Equal(DeliveryOutcome.ReleaseChanged, await RedeemAsync(launch));
        var hidden = PlayableWork(published: false);
        Assert.Equal(DeliveryOutcome.NotFound, await RedeemAsync(launch with { WorkId = hidden.Id }));
        Assert.Single(launches.Redeemed);
        // One play: the redeemed ticket, not the refused ones.
        Assert.Equal([(work.Id, (string?)"player", Now)], plays.Recorded);
    }

    [Fact]
    public async Task Neither_a_test_nor_a_preview_is_a_play()
    {
        var work = PlayableWork(says: Parts());
        previews.Shown.Add((work.Id, "five"));
        LaunchRow play = new(Guid.NewGuid(), work.Id, work.ActiveReleaseId!.Value, null, Test: false);
        var preview = play with { Id = Guid.NewGuid(), Preview = "five", Files = ["five/index.html"] };

        Assert.Equal(DeliveryOutcome.Ok, await RedeemAsync(play with { Id = Guid.NewGuid(), Subject = "editor", Test = true }));
        Assert.Equal(DeliveryOutcome.Ok, await RedeemAsync(preview));
        Assert.Equal(Now.AddMinutes(30), launches.Redeemed[^1].Expires);
        Assert.Empty(plays.Recorded);
        Assert.Equal(DeliveryOutcome.Ok, await RedeemAsync(play));
        Assert.Equal([(work.Id, (string?)null, Now)], plays.Recorded);

        // The maker turned it off between the start and the first page.
        previews.Shown.Clear();
        Assert.Equal(DeliveryOutcome.NotFound, await RedeemAsync(preview));
        Assert.Equal(DeliveryOutcome.Ok, await RedeemAsync(preview with { Subject = "editor", Test = true }));
    }

    [Fact]
    public async Task An_editor_tests_any_validated_version_of_the_work_before_activating_it()
    {
        var work = PlayableWork();
        var update = new EditableRelease(work.Id);
        var deleted = new EditableRelease(work.Id, validated: false);
        var otherWorks = new EditableRelease(PlayableWork().Id);
        releases.Releases.AddRange([update, deleted, otherWorks]);
        async Task<DeliveryOutcome> TestAsync(string subject, Guid release) =>
            (await LaunchAsync(new(subject, work.Id, Test: true, ReleaseId: release))).Outcome;

        Assert.Equal(DeliveryOutcome.Ok, await TestAsync("editor", update.Id));
        var added = Assert.Single(launches.Added).Launch;
        Assert.Equal((work.Id, update.Id, true), (added.WorkId, added.ReleaseId, added.Test));
        // Only an editor tests, and only a validated version of this work.
        Assert.Equal(DeliveryOutcome.NotFound, await TestAsync("player", update.Id));
        foreach (var release in new[] { deleted.Id, otherWorks.Id, Guid.NewGuid() })
            Assert.Equal(DeliveryOutcome.NotFound, await TestAsync("editor", release));
        Assert.Single(launches.Added);

        // It redeems while its version stays validated, active or not.
        Assert.Equal(DeliveryOutcome.Ok, await RedeemAsync(added));
        update.Invalidate();
        Assert.Equal(DeliveryOutcome.ReleaseChanged, await RedeemAsync(added));
        Assert.Empty(plays.Recorded);
    }

    [Theory]
    [InlineData("player", false)]
    [InlineData("editor", true)]
    public async Task A_preview_loads_only_the_files_it_names_for_everyone(string subject, bool test)
    {
        var work = PlayableWork(says: Parts());
        previews.Shown.Add((work.Id, "five"));
        LaunchRow launch = new(Guid.NewGuid(), work.Id, work.ActiveReleaseId!.Value, subject, test, "five", ["five/index.html"]);
        foreach (var path in new[] { "five/index.html", "five/a.js", "index.html" })
            launches.Files[(launch.ReleaseId, path)] = new(10, new string('d', 64), "text/html");
        launches.BySession = launch;
        async Task<DeliveryOutcome> Get(string path) => (await FileAsync(launch.Id, path, new string('s', 43))).Outcome;

        Assert.Equal(DeliveryOutcome.Ok, await Get("five/index.html"));
        foreach (var path in new[] { "five/a.js", "index.html", "FIVE/index.html", "five/../index.html", "five/" })
            Assert.Equal(DeliveryOutcome.NotFound, await Get(path));
        // One that names none loads what it needs, like the work itself.
        launches.BySession = launch with { Files = null };
        Assert.Equal(DeliveryOutcome.Ok, await Get("index.html"));
        launches.BySession = launch;
        previews.Shown.Clear();
        Assert.Equal(test ? DeliveryOutcome.Ok : DeliveryOutcome.NotFound, await Get("five/index.html"));
    }

    [Fact]
    public async Task A_file_request_checks_host_path_storage_and_session_before_access()
    {
        var work = PlayableWork();
        var launch = new LaunchRow(Guid.NewGuid(), work.Id, work.ActiveReleaseId!.Value, "player", false);
        launches.BySession = launch;
        launches.Files[(launch.ReleaseId, "index.html")] = new(120, new string('c', 64), "text/html");
        var session = new string('s', 43);
        async Task<DeliveryOutcome> Get(Guid? launchId, string? path, string? cookie) =>
            (await FileAsync(launchId, path, cookie)).Outcome;

        Assert.Equal(DeliveryOutcome.NotFound, await Get(null, "index.html", session));
        // The address without a name is no file, also not the first page.
        foreach (var path in new[] { null, "", new string('a', PackagePath.MaxLength + 1) })
            Assert.Equal(DeliveryOutcome.NotFound, await Get(launch.Id, path, session));
        delivery.CanServeFiles = false;
        Assert.Equal(DeliveryOutcome.Unavailable, await Get(launch.Id, "index.html", null));
        delivery.CanServeFiles = true;
        Assert.Equal(DeliveryOutcome.NotFound, await Get(launch.Id, "index.html", null));
        Assert.Equal(DeliveryOutcome.NotFound, await Get(launch.Id, "index.html", "short"));
        Assert.Empty(launches.SessionLookups);
        Assert.Equal(0, works.Reads);

        // Finding the session reads nothing about the work, so the endpoint can count the request before access.
        var found = await FileSessions().Handle(new FindWorkFileSessionQuery(launch.Id, "index.html", session),
            CancellationToken.None);
        Assert.Equal(new WorkFileSession(launch, "index.html", Now), found.Value);
        Assert.Equal(0, works.Reads);
        var granted = await Files().Handle(new GetWorkFileQuery(found.Value!), CancellationToken.None);
        Assert.Equal(new WorkFileGrant(launch.ReleaseId, "index.html", launches.Files[(launch.ReleaseId, "index.html")],
            Workspace, 50, "player"),
            granted.Value);
        Assert.Equal([(launch.Id, LaunchTokens.Hash(session), Now)], launches.SessionLookups);
    }

    [Fact]
    public async Task Every_file_request_rechecks_access_and_the_launched_releases_inventory()
    {
        var work = PlayableWork();
        var launch = new LaunchRow(Guid.NewGuid(), work.Id, work.ActiveReleaseId!.Value, null, false);
        launches.BySession = launch;
        launches.Files[(launch.ReleaseId, "game.mjs")] = new(10, new string('d', 64), "text/javascript");
        async Task<DeliveryOutcome> Get(string path = "game.mjs") =>
            (await FileAsync(launch.Id, path, new string('s', 43))).Outcome;

        Assert.Equal(DeliveryOutcome.Ok, await Get());
        foreach (var path in new[] { "missing.js", "GAME.mjs", "../game.mjs", "a\\game.mjs", "ayr.json", "mimetype", "__ayr/work.ayr" })
            Assert.Equal(DeliveryOutcome.NotFound, await Get(path));
        delivery.Missing.Add((launch.ReleaseId, "game.mjs"));
        Assert.Equal(DeliveryOutcome.FileUnavailable, await Get());
        delivery.Missing.Clear();
        // The publisher activates another release: the work in progress keeps loading the one it launched...
        work.ActiveReleaseId = Guid.NewGuid();
        Assert.Equal(DeliveryOutcome.Ok, await Get());
        // ...until that release is deleted (by its publisher or the retention policy).
        launches.Invalidated.Add(launch.ReleaseId);
        Assert.Equal(DeliveryOutcome.NotFound, await Get());
        launches.Invalidated.Clear();
        Assert.All(launches.FileLookups, lookup => Assert.Equal(work.Id, lookup.Item1));
        work.ActiveReleaseId = launch.ReleaseId;
        launches.BySession = null;
        Assert.Equal(DeliveryOutcome.NotFound, await Get());
        launches.BySession = launch with { WorkId = PlayableWork(published: false).Id };
        Assert.Equal(DeliveryOutcome.NotFound, await Get());
        entitlements.Error = new InvalidOperationException("control plane down");
        launches.BySession = launch;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Get());
    }

    [Fact]
    public async Task A_test_counts_towards_the_workspaces_limit()
    {
        var work = PlayableWork(published: false);
        var launch = new LaunchRow(Guid.NewGuid(), work.Id, work.ActiveReleaseId!.Value, "editor", true);
        launches.BySession = launch;
        launches.Files[(launch.ReleaseId, "index.html")] = new(5, new string('e', 64), "text/html");

        var granted = await FileAsync(launch.Id, "index.html", new string('s', 43));
        Assert.Equal(DeliveryOutcome.Ok, granted.Outcome);
        Assert.Equal(DownloadRoom.Counted,
            await new ReserveDeliveryCommandHandler(meter).Handle(new ReserveDeliveryCommand(granted.Value!, 5),
            CancellationToken.None));
        Assert.Equal([(Workspace, 50, launch.Subject, 5L)], meter.Counted);
    }

    [Fact]
    public async Task A_players_session_is_renewed_in_its_last_hour_up_to_twelve_hours()
    {
        var redeemed = Now.AddHours(-1.5);
        var launch = new LaunchRow(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "player", Test: false,
            RedeemedAt: redeemed, SessionExpiresAt: redeemed.Add(LaunchTokens.PlaySession));
        var handler = new RenewWorkSessionCommandHandler(launches);
        Task<DateTimeOffset?> Renew(LaunchRow row, DateTimeOffset at) =>
            handler.Handle(new RenewWorkSessionCommand(new WorkFileSession(row, "index.html", at)),
                CancellationToken.None);

        // Half an hour left: another two hours from now.
        Assert.Equal(Now.AddHours(2), await Renew(launch, Now));
        Assert.Equal([(launch.Id, Now, Now.AddHours(2))], launches.Renewals);
        // More than an hour left: nothing is written.
        Assert.Null(await Renew(launch, Now.AddHours(-1)));
        // Never past twelve hours from the redemption...
        var late = launch with { SessionExpiresAt = redeemed.AddHours(11.5) };
        Assert.Equal(redeemed.AddHours(12), await Renew(late, redeemed.AddHours(11)));
        // ...so a session at its cap isn't renewed, and neither is an expired one.
        Assert.Null(await Renew(launch with { SessionExpiresAt = redeemed.AddHours(12) }, redeemed.AddHours(11.5)));
        Assert.Null(await Renew(launch, launch.SessionExpiresAt!.Value));
        Assert.Null(await Renew(launch with { RedeemedAt = null }, Now));
        Assert.Null(await Renew(launch with { Preview = "five" }, Now));
        Assert.Equal(2, launches.Renewals.Count);
        // A session another request renewed first (or that expired in between) isn't moved.
        launches.Renews = false;
        Assert.Null(await Renew(launch, Now));
    }

    [Fact]
    public async Task Served_bytes_count_as_downloads()
    {
        var grant = new WorkFileGrant(Guid.NewGuid(), "index.html", new(100, "sha", "text/html"), Workspace, 7, "player");
        var handler = new ReserveDeliveryCommandHandler(meter);

        Assert.Equal(DownloadRoom.Counted, await handler.Handle(new ReserveDeliveryCommand(grant, 16), CancellationToken.None));
        meter.Reserves = false;
        Assert.Equal(DownloadRoom.MonthSpent, await handler.Handle(new ReserveDeliveryCommand(grant, 100), CancellationToken.None));
        Assert.Equal([(Workspace, 7, "player", 16L), (Workspace, 7, "player", 100L)], meter.Counted);
    }

    private sealed class FakeDelivery : IWorkDeliveryConfig
    {
        public bool Enabled { get; set; } = true;
        public bool CanServeFiles { get; set; } = true;
        public HashSet<(Guid, string)> Missing { get; } = [];

        public bool HasFile(Guid releaseId, string path) => !Missing.Contains((releaseId, path));
        public IReadOnlyCollection<string> EngineFiles => [];
    }

    private sealed class FakePreviews : IPreviewStore
    {
        public HashSet<(Guid, string)> Shown { get; } = [];

        public Task<bool> IsShownAsync(Guid workId, string preview, CancellationToken ct) =>
            Task.FromResult(Shown.Contains((workId, preview)));

        public Task<IReadOnlyList<string>> HiddenAsync(Guid workId, CancellationToken ct) => throw new NotSupportedException();

        public Task ShowAsync(Guid workId, Guid releaseId, WorkPreview preview, bool shown, DateTimeOffset now, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<PreviewWin?> WinAsync(Guid workId, Guid launchId, string subject, DateTimeOffset now, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<PreviewProgress> ProgressAsync(Guid workId, IReadOnlyList<string> challenges, string subject, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class FakeUsage : IWorkspaceDeliveryUsage
    {
        public long Bytes { get; set; }

        public Task<IReadOnlyDictionary<string, long>> GetManyAsync(IReadOnlyCollection<string> workspaceIds,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, long>>(workspaceIds.ToDictionary(id => id, _ => Bytes));
    }

    private sealed class FakeMeter : IDeliveryMeter
    {
        public bool Reserves { get; set; } = true;
        public List<(string, int?, string?, long)> Counted { get; } = [];

        public bool HasShare { get; set; } = true;

        public Task<DownloadRoom> CountAsync(string workspaceId, int? limitMb, string? subject, long bytes, CancellationToken ct = default)
        {
            Counted.Add((workspaceId, limitMb, subject, bytes));
            return Task.FromResult(Reserves ? DownloadRoom.Counted : DownloadRoom.MonthSpent);
        }

        public Task<bool> MayStartAsync(string workspaceId, int? limitMb, string? subject, CancellationToken ct = default) =>
            Task.FromResult(HasShare);
    }

    private sealed class FakePlays : IPlayRecorder
    {
        public List<(Guid, string?, DateTimeOffset)> Recorded { get; } = [];

        public Task RecordAsync(StartedPlay play, CancellationToken ct = default)
        {
            Recorded.Add((play.WorkId, play.Subject, play.At));
            return Task.CompletedTask;
        }

        public Task ReportAsync(ReportPlayCommand report, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeLaunches : ILaunchStore
    {
        public List<NewLaunch> Added { get; } = [];
        public LaunchRow? ByTicket { get; set; }
        public LaunchRow? BySession { get; set; }
        public bool Redeems { get; set; } = true;
        public Dictionary<(Guid, string), DeliveredFile> Files { get; } = new();
        public List<(Guid, string, DateTimeOffset)> TicketLookups { get; } = [];
        public List<(Guid, string, DateTimeOffset)> SessionLookups { get; } = [];
        public List<(Guid Id, string Hash, DateTimeOffset At, DateTimeOffset Expires)> Redeemed { get; } = [];
        public HashSet<Guid> Invalidated { get; } = [];
        public List<(Guid, Guid, string)> FileLookups { get; } = [];
        public bool Renews { get; set; } = true;
        public List<(Guid, DateTimeOffset, DateTimeOffset)> Renewals { get; } = [];

        /// <summary>The versions that were weighed, and how many files of each. Null for all.</summary>
        public List<(Guid, int?)> Sizes { get; } = [];

        public void Add(NewLaunch launch) => Added.Add(launch);

        public Task<bool> ShowAsync(Guid workId, Guid launchId, string? subject, DateTimeOffset now, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<string?> FindEntryAsync(Guid workId, Guid releaseId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<long> SizeAsync(Guid releaseId, IReadOnlyCollection<string>? files, IReadOnlyCollection<string> except,
            CancellationToken ct = default)
        {
            Sizes.Add((releaseId, files?.Count));
            return Task.FromResult(1000L);
        }

        public Task<LaunchRow?> FindByTicketAsync(Guid launchId, string ticketHash, DateTimeOffset now,
            CancellationToken ct = default)
        {
            TicketLookups.Add((launchId, ticketHash, now));
            return Task.FromResult(ByTicket);
        }

        public Task<bool> RedeemAsync(Guid launchId, string sessionHash, DateTimeOffset now,
            DateTimeOffset sessionExpiresAt, CancellationToken ct = default)
        {
            if (Redeems)
                Redeemed.Add((launchId, sessionHash, now, sessionExpiresAt));
            return Task.FromResult(Redeems);
        }

        public Task<LaunchRow?> FindBySessionAsync(Guid launchId, string sessionHash, DateTimeOffset now,
            CancellationToken ct = default)
        {
            SessionLookups.Add((launchId, sessionHash, now));
            return Task.FromResult(BySession);
        }

        public Task<bool> RenewSessionAsync(Guid launchId, DateTimeOffset now, DateTimeOffset expiresAt,
            CancellationToken ct = default)
        {
            if (Renews)
                Renewals.Add((launchId, now, expiresAt));
            return Task.FromResult(Renews);
        }

        public Task<DeliveredFile?> FindFileAsync(Guid workId, Guid releaseId, string path,
            CancellationToken ct = default)
        {
            FileLookups.Add((workId, releaseId, path));
            return Task.FromResult(Invalidated.Contains(releaseId) ? null : Files.GetValueOrDefault((releaseId, path)));
        }
    }
}
