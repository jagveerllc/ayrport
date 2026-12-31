using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Ayrport.Application.Plays;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Application;

/// <summary>
/// Player and editor launches, one-use tickets, redemption, release validation, file access and metering.
/// </summary>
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
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly FakeWorks works = new();
    private readonly FakeMemberships memberships = new FakeMemberships().With(Workspace, "editor", WorkspaceRole.Member);
    private readonly FakeEntitlements entitlements = new FakeEntitlements()
        .With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
            Limits: new Dictionary<string, int?> { ["monthly_delivery_mb"] = 50 }));
    private readonly FixedClock clock = new(Now);

    private WorkReadService Access() => new(works, new FakeGrants(), entitlements, memberships, new FakeMakers(), clock, usage);

    /// <summary>A published public work with an active release, as players' access and the studio's row see it.</summary>
    private EditableWork PlayableWork(bool published = true)
    {
        var work = store.Add(new EditableWork(Workspace, WorkAudience.Public)
        {
            IsPublished = published, ActiveReleaseId = Guid.NewGuid(), MetadataRevision = 2
        });
        releases.Releases.Add(new EditableRelease(work.Id) { Id = work.ActiveReleaseId!.Value });
        works.With(new WorkSnapshot(work.Id, Workspace, WorkAudience.Public, published, true, false));
        return work;
    }

    private LaunchWorkCommandHandler Launch() =>
        new(delivery, Access(), store, releases, launches, unitOfWork, meter, clock);
    private readonly FakePlays plays = new();
    private RedeemLaunchCommandHandler Redeem() =>
        new(Access(), store, releases, launches, plays);
    private FindWorkFileSessionQueryHandler FileSessions() => new(delivery, launches, clock);
    private GetWorkFileQueryHandler Files() => new(delivery, Access(), launches);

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
    public async Task A_release_without_an_artifact_profile_cannot_launch_or_preview()
    {
        var work = PlayableWork();
        var legacy = new EditableRelease(work.Id) { ArtifactJson = null };
        releases.Releases.Add(legacy);
        work.ActiveReleaseId = legacy.Id;
        Assert.Equal(DeliveryOutcome.NotFound, (await Launch().Handle(
            new LaunchWorkCommand("player", work.Id, false), CancellationToken.None)).Outcome);
        Assert.Equal(DeliveryOutcome.NotFound, (await Launch().Handle(
            new LaunchWorkCommand("editor", work.Id, true, legacy.Id), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task A_launch_is_a_one_use_one_minute_ticket_for_the_active_release()
    {
        var work = PlayableWork();

        var result = await Launch().Handle(new LaunchWorkCommand("player", work.Id, false), CancellationToken.None);

        Assert.Equal(DeliveryOutcome.Ok, result.Outcome);
        var issued = result.Value!;
        var added = Assert.Single(launches.Added);
        Assert.Equal(new NewLaunch(issued.LaunchId, work.Id, work.ActiveReleaseId!.Value, "player", false,
            LaunchTokens.Hash(issued.Ticket), Now.AddMinutes(1)), added);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", issued.Ticket);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", issued.BridgeNonce);
        Assert.NotEqual(issued.Ticket, issued.BridgeNonce);
        Assert.Equal((Now.AddMinutes(1), true), (issued.ExpiresAt, issued.CanSave));
        Assert.Equal(1, unitOfWork.Saved);

        var anonymous = await Launch().Handle(new LaunchWorkCommand(null, work.Id, false), CancellationToken.None);
        Assert.False(anonymous.Value!.CanSave);
    }

    [Fact]
    public async Task A_launch_needs_delivery_access_the_allowance_and_an_active_release()
    {
        var work = PlayableWork();
        var draft = PlayableWork(published: false);

        delivery.Enabled = false;
        Assert.Equal(DeliveryOutcome.Unavailable, (await Launch().Handle(new LaunchWorkCommand("player", work.Id, false),
            CancellationToken.None)).Outcome);
        Assert.Equal(0, works.Reads);
        delivery.Enabled = true;

        Assert.Equal(DeliveryOutcome.NotFound, (await Launch().Handle(new LaunchWorkCommand("player", draft.Id, false),
            CancellationToken.None)).Outcome);
        Assert.Equal(DeliveryOutcome.NotFound, (await Launch().Handle(new LaunchWorkCommand("player", Guid.NewGuid(),
            false), CancellationToken.None)).Outcome);
        // A draft's preview is for its editors.
        Assert.Equal(DeliveryOutcome.Ok, (await Launch().Handle(new LaunchWorkCommand("editor", draft.Id, true),
            CancellationToken.None)).Outcome);
        Assert.True(Assert.Single(launches.Added).Preview);

        usage.Bytes = 50L * 1024 * 1024;
        Assert.Equal(DeliveryOutcome.DownloadLimit, (await Launch().Handle(
            new LaunchWorkCommand("player", work.Id, false), CancellationToken.None)).Outcome);
        // The workspace's own people go on to twice the limit.
        Assert.Equal(DeliveryOutcome.Ok, (await Launch().Handle(new LaunchWorkCommand("editor", draft.Id, true),
            CancellationToken.None)).Outcome);
        usage.Bytes *= 2;
        Assert.Equal(DeliveryOutcome.DownloadLimit, (await Launch().Handle(
            new LaunchWorkCommand("editor", draft.Id, true), CancellationToken.None)).Outcome);
        usage.Bytes = 0;

        work.ActiveReleaseId = null;
        Assert.Equal(DeliveryOutcome.NotFound, (await Launch().Handle(new LaunchWorkCommand("player", work.Id, false),
            CancellationToken.None)).Outcome);
        Assert.Equal(2, launches.Added.Count);
    }

    [Fact]
    public void A_ticket_is_32_to_128_characters_on_a_launch_host()
    {
        var validator = new FindLaunchTicketQueryValidator();
        var problem = "This launch link isn't valid. Start the game again.";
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
        Assert.Equal(DeliveryOutcome.LaunchExpired, (await Redeem().Handle(new RedeemLaunchCommand(
            new LaunchTicket(launch, Now)), CancellationToken.None)).Outcome);
        launches.Redeems = true;
        work.ActiveReleaseId = Guid.NewGuid();
        Assert.Equal(DeliveryOutcome.ReleaseChanged, (await Redeem().Handle(new RedeemLaunchCommand(
            new LaunchTicket(launch, Now)), CancellationToken.None)).Outcome);
        var hidden = PlayableWork(published: false);
        Assert.Equal(DeliveryOutcome.NotFound, (await Redeem().Handle(new RedeemLaunchCommand(new LaunchTicket(
            launch with { WorkId = hidden.Id }, Now)), CancellationToken.None)).Outcome);
        Assert.Single(launches.Redeemed);
        // One play: the redeemed ticket, not the refused ones.
        Assert.Equal([(work.Id, (string?)"player", Now)], plays.Recorded);
    }

    [Fact]
    public async Task A_publishers_preview_is_not_a_play()
    {
        var work = PlayableWork();
        var preview = new LaunchRow(Guid.NewGuid(), work.Id, work.ActiveReleaseId!.Value, "editor", true);

        Assert.Equal(DeliveryOutcome.Ok, (await Redeem().Handle(new RedeemLaunchCommand(new LaunchTicket(preview, Now)),
            CancellationToken.None)).Outcome);
        Assert.Empty(plays.Recorded);
        var anonymous = preview with { Id = Guid.NewGuid(), Subject = null, Preview = false };
        Assert.Equal(DeliveryOutcome.Ok, (await Redeem().Handle(new RedeemLaunchCommand(
            new LaunchTicket(anonymous, Now)), CancellationToken.None)).Outcome);
        Assert.Equal([(work.Id, (string?)null, Now)], plays.Recorded);
    }

    [Fact]
    public async Task An_editor_previews_any_validated_release_of_the_work_before_activating_it()
    {
        var work = PlayableWork();
        var update = new EditableRelease(work.Id);
        var deleted = new EditableRelease(work.Id, validated: false);
        var otherWorks = new EditableRelease(PlayableWork().Id);
        releases.Releases.AddRange([update, deleted, otherWorks]);
        Task<DeliveryResult<IssuedLaunch>> LaunchAsync(string subject, bool preview, Guid release) =>
            Launch().Handle(new LaunchWorkCommand(subject, work.Id, preview, release), CancellationToken.None);

        Assert.Equal(DeliveryOutcome.Ok, (await LaunchAsync("editor", true, update.Id)).Outcome);
        var added = Assert.Single(launches.Added);
        Assert.Equal((work.Id, update.Id, true), (added.WorkId, added.ReleaseId, added.Preview));
        // Only a preview chooses its release, only an editor previews, and only a validated release of this work.
        Assert.Equal(DeliveryOutcome.NotFound, (await LaunchAsync("editor", false, update.Id)).Outcome);
        Assert.Equal(DeliveryOutcome.NotFound, (await LaunchAsync("player", true, update.Id)).Outcome);
        Assert.Equal(DeliveryOutcome.NotFound, (await LaunchAsync("editor", true, deleted.Id)).Outcome);
        Assert.Equal(DeliveryOutcome.NotFound, (await LaunchAsync("editor", true, otherWorks.Id)).Outcome);
        Assert.Equal(DeliveryOutcome.NotFound, (await LaunchAsync("editor", true, Guid.NewGuid())).Outcome);
        Assert.Single(launches.Added);

        // The preview redeems while its release stays validated, active or not, and serves that release's files.
        var preview = new LaunchRow(added.Id, work.Id, update.Id, "editor", true);
        Assert.Equal(DeliveryOutcome.Ok, (await Redeem().Handle(new RedeemLaunchCommand(new LaunchTicket(preview, Now)),
            CancellationToken.None)).Outcome);
        update.IsValidated = false;
        Assert.Equal(DeliveryOutcome.ReleaseChanged, (await Redeem().Handle(new RedeemLaunchCommand(
            new LaunchTicket(preview with { Id = Guid.NewGuid() }, Now)), CancellationToken.None)).Outcome);
        Assert.Empty(plays.Recorded);
    }

    [Fact]
    public async Task A_file_request_checks_host_path_storage_and_session_before_access()
    {
        var work = PlayableWork();
        var launch = new LaunchRow(Guid.NewGuid(), work.Id, work.ActiveReleaseId!.Value, "player", false);
        launches.BySession = launch;
        launches.Files[(launch.ReleaseId, "index.html")] = new ReleaseFile(120, new string('c', 64));
        var session = new string('s', 43);
        async Task<DeliveryOutcome> Get(Guid? launchId, string? path, string? cookie) =>
            (await FileAsync(launchId, path, cookie)).Outcome;

        Assert.Equal(DeliveryOutcome.NotFound, await Get(null, "index.html", session));
        Assert.Equal(DeliveryOutcome.NotFound, await Get(launch.Id, "../secrets", session));
        Assert.Equal(DeliveryOutcome.NotFound, await Get(launch.Id, "a\\b.js", session));
        delivery.CanServeFiles = false;
        Assert.Equal(DeliveryOutcome.Unavailable, await Get(launch.Id, "index.html", null));
        delivery.CanServeFiles = true;
        Assert.Equal(DeliveryOutcome.NotFound, await Get(launch.Id, "index.html", null));
        Assert.Equal(DeliveryOutcome.NotFound, await Get(launch.Id, "index.html", "short"));
        Assert.Empty(launches.SessionLookups);
        Assert.Equal(0, works.Reads);

        // Finding the session reads nothing about the work, so the endpoint can count the request before access.
        var found = await FileSessions().Handle(new FindWorkFileSessionQuery(launch.Id, null, session),
            CancellationToken.None);
        Assert.Equal(new WorkFileSession(launch, "index.html", Now), found.Value);
        Assert.Equal(0, works.Reads);
        var granted = await Files().Handle(new GetWorkFileQuery(found.Value!), CancellationToken.None);
        Assert.Equal(new WorkFileGrant(launch.ReleaseId, "index.html", 120, new string('c', 64), Workspace, 50, launch.Subject),
            granted.Value);
        Assert.Equal([(launch.Id, LaunchTokens.Hash(session), Now)], launches.SessionLookups);
    }

    [Fact]
    public async Task Every_file_request_rechecks_access_and_the_launched_releases_inventory()
    {
        var work = PlayableWork();
        var launch = new LaunchRow(Guid.NewGuid(), work.Id, work.ActiveReleaseId!.Value, null, false);
        launches.BySession = launch;
        launches.Files[(launch.ReleaseId, "game.mjs")] = new ReleaseFile(10, new string('d', 64));
        async Task<DeliveryOutcome> Get(string path = "game.mjs") =>
            (await FileAsync(launch.Id, path, new string('s', 43))).Outcome;

        Assert.Equal(DeliveryOutcome.Ok, await Get());
        Assert.Equal(DeliveryOutcome.NotFound, await Get("missing.js"));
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
    public async Task Preview_file_delivery_counts_towards_the_workspace_limit()
    {
        var work = PlayableWork(published: false);
        var launch = new LaunchRow(Guid.NewGuid(), work.Id, work.ActiveReleaseId!.Value, "editor", true);
        launches.BySession = launch;
        launches.Files[(launch.ReleaseId, "index.html")] = new ReleaseFile(5, new string('e', 64));

        var granted = await FileAsync(launch.Id, "index.html", new string('s', 43));
        Assert.Equal(DeliveryOutcome.Ok, granted.Outcome);
        Assert.Equal(DownloadRoom.Counted, await new ReserveDeliveryCommandHandler(meter).Handle(new ReserveDeliveryCommand(granted.Value!, 5),
            CancellationToken.None));
        Assert.Equal([(Workspace, 50, launch.Subject, 5L)], meter.Counted);
    }

    [Fact]
    public async Task A_players_session_is_renewed_in_its_last_hour_up_to_twelve_hours()
    {
        var redeemed = Now.AddHours(-1.5);
        var launch = new LaunchRow(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "player", false,
            redeemed, redeemed.Add(LaunchTokens.PlaySession));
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
        Assert.Equal(2, launches.Renewals.Count);
        // A session another request renewed first (or that expired in between) isn't moved.
        launches.Renews = false;
        Assert.Null(await Renew(launch, Now));
    }

    [Fact]
    public async Task Served_bytes_count_as_downloads()
    {
        var grant = new WorkFileGrant(Guid.NewGuid(), "index.html", 100, "sha", Workspace, 7, "player");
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
        public bool IsEngineFile(string sha256) => false;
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
        public Dictionary<(Guid, string), ReleaseFile> Files { get; } = new();
        public List<(Guid, string, DateTimeOffset)> TicketLookups { get; } = [];
        public List<(Guid, string, DateTimeOffset)> SessionLookups { get; } = [];
        public List<(Guid, string, DateTimeOffset, DateTimeOffset)> Redeemed { get; } = [];
        public HashSet<Guid> Invalidated { get; } = [];
        public List<(Guid, Guid, string)> FileLookups { get; } = [];
        public bool Renews { get; set; } = true;
        public List<(Guid, DateTimeOffset, DateTimeOffset)> Renewals { get; } = [];

        public void Add(NewLaunch launch) => Added.Add(launch);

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

        public Task<ReleaseFile?> FindFileAsync(Guid workId, Guid releaseId, string path,
            CancellationToken ct = default)
        {
            FileLookups.Add((workId, releaseId, path));
            return Task.FromResult(Invalidated.Contains(releaseId) ? null : Files.GetValueOrDefault((releaseId, path)));
        }
    }
}
