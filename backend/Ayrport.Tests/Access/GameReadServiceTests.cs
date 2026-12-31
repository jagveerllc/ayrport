using Ayrport.Application.Access;
using Ayrport.Application.GameServices;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Access;

public sealed class GameReadServiceTests
{
    private const string WorkspaceId = "ws_creator";
    private static readonly Guid GameId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    private sealed class OnlyMember : IPlayerAdmission
    {
        public Task<bool> AdmittedAsync(string? subject, CancellationToken ct) => Task.FromResult(subject == "member");
    }

    [Fact]
    public async Task InstanceSwitchRechecksPrivateMembershipOnOldSessionsAndLaunches()
    {
        var access = new Fixture(GameAudience.Public, admission: new OnlyMember()).Service;
        foreach (var visitor in new string?[] { null, "removed" })
        {
            Assert.Equal(AccessDecision.NotFound, (await access.ReadAsync(GameId, visitor)).Decision);
            Assert.Equal(AccessDecision.NotFound, (await access.ReadAsync(GameId, visitor, false)).Decision);
        }
        Assert.Equal(AccessDecision.Allowed, (await access.ReadAsync(GameId, "member")).Decision);
    }

    [Fact]
    public async Task Free_recipient_can_read_a_person_shared_game_but_unknown_player_cannot()
    {
        var fixture = new Fixture(GameAudience.People);
        fixture.Grants.Grant = new(GameId, "free-player");
        var allowed = await fixture.Service.ReadAsync(GameId, "free-player");
        var denied = await fixture.Service.ReadAsync(GameId, "stranger");

        Assert.Equal(AccessDecision.Allowed, allowed.Decision);
        Assert.Equal("An adventure", allowed.Game?.Title);
        Assert.Equal(AccessDecision.NotFound, denied.Decision);
        Assert.Null(denied.Game);
        Assert.Equal(2, fixture.Grants.Reads);
    }

    [Fact]
    public async Task Public_game_rechecks_publisher_expiry_without_a_player_identity()
    {
        var fixture = new Fixture(GameAudience.Public);
        Assert.Equal(AccessDecision.Allowed, (await fixture.Service.ReadAsync(GameId, null)).Decision);
        fixture.Entitlements.Value = new(WorkspaceId, true, Now);
        var offline = await fixture.Service.ReadAsync(GameId, null);
        Assert.Equal(AccessDecision.PublisherOffline, offline.Decision);
        Assert.Null(offline.Game);
        Assert.Equal(2, fixture.Entitlements.Reads);
        Assert.Equal(0, fixture.Grants.Reads);
        Assert.Equal(0, fixture.Memberships.Reads);
    }

    [Theory]
    [InlineData(GameAudience.Public, true, false, AccessDecision.TitleOffline)]
    [InlineData(GameAudience.Public, false, false, AccessDecision.NotFound)]
    [InlineData(GameAudience.Public, true, true, AccessDecision.NotFound)]
    [InlineData(GameAudience.Team, true, false, AccessDecision.NotFound)]
    public async Task Only_a_title_everyone_could_play_is_said_to_be_offline(
        GameAudience audience, bool wasPublic, bool held, AccessDecision expected)
    {
        var fixture = new Fixture(audience, published: false, wasPublic: wasPublic, held: held);
        var read = await fixture.Service.ReadAsync(GameId, null);
        Assert.Equal(expected, read.Decision);
        Assert.Null(read.Game);
        if (expected != AccessDecision.TitleOffline) return;
        // The same when its publisher may no longer publish.
        fixture.Entitlements.Value = new(WorkspaceId, true, Now);
        Assert.Equal(expected, (await fixture.Service.ReadToPlayAsync(GameId, null)).Decision);
    }

    [Fact]
    public async Task A_signed_in_player_of_a_public_game_costs_no_membership_lookup()
    {
        var fixture = new Fixture(GameAudience.Public);
        Assert.Equal(AccessDecision.Allowed, (await fixture.Service.ReadAsync(GameId, "player")).Decision);
        Assert.Equal(0, fixture.Memberships.Reads);
        // Its editors' preview still asks.
        Assert.Equal(AccessDecision.NotFound, (await fixture.Service.ReadAsync(GameId, "player", preview: true)).Decision);
        Assert.Equal(1, fixture.Memberships.Reads);
    }

    [Fact]
    public async Task A_row_of_titles_asks_for_the_publishers_rights_once_and_stops_at_its_budget()
    {
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        GameDetails Game(Guid id) => new(new GameSnapshot(id, WorkspaceId, GameAudience.Public, true, true, false),
            "game", "A game", "");
        var entitlements = new RowEntitlements();
        var service = new GameReadService(new RowGames(ids.ToDictionary(id => id, Game)), new FakeGrants(),
            entitlements, new FakeMemberships(), new FakeMakers(), TimeProvider.System);

        var row = await service.ReadPlayableAsync([Guid.NewGuid(), .. ids], "player", 2, TimeSpan.FromMinutes(1),
            _ => true, CancellationToken.None);

        Assert.Equal(ids[..2], row.Select(read => read.Game!.Access.Id));
        Assert.Equal((1, 0), (entitlements.Batches, entitlements.Singles));
        Assert.Empty(await service.ReadPlayableAsync(ids, "player", 2, TimeSpan.FromMinutes(1), _ => false,
            CancellationToken.None));

        entitlements.Hang = true;
        Assert.Empty(await service.ReadPlayableAsync(ids, "player", 2, TimeSpan.FromMilliseconds(50), _ => true,
            CancellationToken.None));
        using var gone = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ReadPlayableAsync(ids, "player", 2,
            TimeSpan.FromMinutes(1), _ => true, gone.Token));
    }

    private sealed class RowGames(Dictionary<Guid, GameDetails> games) : IGameRepository
    {
        public Task<GameDetails?> GetAsync(Guid gameId, CancellationToken cancellationToken = default,
            bool current = false) => Task.FromResult(games.GetValueOrDefault(gameId));

        public Task<IReadOnlyList<CatalogCandidate>> ListCatalogCandidatesAsync(string? viewer, CatalogOrder order,
            CatalogCursor? after, int take, CatalogSearch? search = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<GameReleaseNotes?> GetActiveReleaseNotesAsync(Guid gameId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class RowEntitlements : IWorkspaceEntitlements
    {
        public int Batches { get; private set; }
        public int Singles { get; private set; }
        public bool Hang { get; set; }

        public Task<PublishingEntitlement?> GetAsync(string workspaceId, CancellationToken cancellationToken = default)
        {
            Singles++;
            return Task.FromResult<PublishingEntitlement?>(null);
        }

        public async Task<IReadOnlyDictionary<string, PublishingEntitlement?>> GetManyAsync(
            IReadOnlyCollection<string> workspaceIds, CancellationToken cancellationToken = default)
        {
            Batches++;
            if (Hang) await Task.Delay(Timeout.Infinite, cancellationToken);
            return workspaceIds.ToDictionary(id => id,
                id => (PublishingEntitlement?)new PublishingEntitlement(id, true, DateTimeOffset.UtcNow.AddHours(1)));
        }
    }

    [Fact]
    public async Task Provider_outage_does_not_fall_back_to_a_previous_positive_decision()
    {
        var fixture = new Fixture(GameAudience.Public);
        Assert.Equal(AccessDecision.Allowed, (await fixture.Service.ReadAsync(GameId, null)).Decision);
        fixture.Entitlements.Error = new IOException("provider unavailable");
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.ReadAsync(GameId, null));
    }

    [Fact]
    public async Task Draft_preview_requires_current_editor_membership()
    {
        var fixture = new Fixture(GameAudience.Private, published: false);
        fixture.Memberships.Value = new(WorkspaceId, "editor", WorkspaceRole.Member);
        Assert.Equal(AccessDecision.Allowed, (await fixture.Service.ReadAsync(GameId, "editor", preview: true)).Decision);
        fixture.Memberships.Value = new(WorkspaceId, "editor", WorkspaceRole.Viewer);
        Assert.Equal(AccessDecision.NotFound, (await fixture.Service.ReadAsync(GameId, "editor", preview: true)).Decision);
        Assert.Equal(0, fixture.Grants.Reads);
    }

    [Fact]
    public async Task Spent_downloads_pause_play_and_leaves_the_page_and_a_running_game_alone()
    {
        var fixture = new Fixture(GameAudience.Public);
        fixture.Entitlements.Value = new(WorkspaceId, true, Now.AddHours(1),
            Limits: new Dictionary<string, int?> { ["monthly_delivery_mb"] = 1 });
        fixture.Usage.Bytes = 1024 * 1024;

        var read = await fixture.Service.ReadToPlayAsync(GameId, "player");
        Assert.Equal(AccessDecision.DownloadLimit, read.Decision);
        Assert.Null(read.Game);
        Assert.Equal(1, fixture.Usage.Reads);

        Assert.Equal(new DateTimeOffset(Now.Year, Now.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1),
            await fixture.Service.PlayReturnsAtAsync(fixture.Entitlements.Value, "player", CancellationToken.None));
        Assert.Equal(2, fixture.Usage.Reads);

        // A file answers 429 when its bytes don't fit, so other reads skip the usage query.
        var file = await fixture.Service.ReadAsync(GameId, "player", preview: false);
        Assert.Equal(AccessDecision.Allowed, file.Decision);
        Assert.Equal(1, file.Entitlement?.Limit("monthly_delivery_mb"));
        Assert.Equal(2, fixture.Usage.Reads);
        // Everything else is still checked: a lost right ends file requests too.
        fixture.Entitlements.Value = new(WorkspaceId, true, Now);
        Assert.Null((await fixture.Service.ReadAsync(GameId, "player", preview: false)).Game);
    }

    [Fact]
    public async Task Retired_formats_cannot_be_read_or_open_player_services()
    {
        var caller = new GameServiceCaller(GameId, "player", Preview: false);
        await new GameServiceAccess(new Fixture(GameAudience.Public).Service).RequireAsync(caller);
        foreach (var kind in new[] { PublicationKinds.Story, PublicationKinds.Poem, PublicationKinds.Image, PublicationKinds.Track })
        {
            var fixture = new Fixture(GameAudience.Public, kind: kind);
            Assert.Equal(AccessDecision.NotFound, (await fixture.Service.ReadAsync(GameId, caller.Subject)).Decision);
            var services = new GameServiceAccess(fixture.Service);
            var error = await Assert.ThrowsAsync<GameServiceException>(() => services.RequireAsync(caller));
            Assert.Equal(404, error.Status);
        }
    }

    [Fact]
    public async Task A_purchase_is_additional_to_the_audience_and_publisher_checks_and_rechecked_for_files()
    {
        var sale = new Sale { Granted = true };
        var fixture = new Fixture(GameAudience.Public, sale: sale);
        var purchased = await fixture.Service.ReadAsync(GameId, "buyer");
        Assert.Equal(AccessDecision.Allowed, purchased.Decision);
        Assert.Null(purchased.Game!.Purchase);
        Assert.Null(purchased.Unbought);
        sale.Granted = false;
        Assert.Null((await fixture.Service.ReadAsync(GameId, "buyer", preview: false)).Game);
        var refunded = await fixture.Service.ReadAsync(GameId, "buyer");
        Assert.Null(refunded.Game);
        Assert.Equal(3, sale.Reads);
        // Without a marketplace verifier, the page stays locked and cannot advertise a new sale.
        Assert.Equal(AccessDecision.NotFound, refunded.Decision);
        var purchase = refunded.Unbought!.Purchase!;
        Assert.Empty(purchase.Url);
        Assert.Empty(purchase.Offers);

        sale.Granted = true;
        fixture.Entitlements.Value = new(WorkspaceId, true, Now);
        Assert.Equal(AccessDecision.PublisherOffline, (await fixture.Service.ReadAsync(GameId, "buyer")).Decision);
        var privateGame = new Fixture(GameAudience.Private, sale: sale);
        var secret = await privateGame.Service.ReadAsync(GameId, "buyer");
        Assert.True(secret is { Game: null, Unbought: null });
        Assert.Null((await privateGame.Service.ReadAsync(GameId, "buyer", preview: true)).Game);
        Assert.Equal(3, sale.Reads);
    }

    [Fact]
    public async Task An_operator_opens_a_public_title_for_sale_without_buying_it_and_no_private_one()
    {
        var sale = new Sale();
        var operators = new OperatorOptions { Subjects = ["operator"] };
        var fixture = new Fixture(GameAudience.Public, sale: sale, operators: operators);
        var opened = await fixture.Service.ReadAsync(GameId, "operator", preview: false);
        Assert.Equal(AccessDecision.Allowed, opened.Decision);
        Assert.Null(opened.Game!.Purchase);
        Assert.Null(opened.Unbought);
        Assert.Equal(0, sale.Reads);
        Assert.Null((await fixture.Service.ReadAsync(GameId, "buyer")).Game);
        Assert.Null((await fixture.Service.ReadAsync(GameId, subject: null)).Game);

        var privateGame = new Fixture(GameAudience.Private, sale: sale, operators: operators);
        Assert.True(await privateGame.Service.ReadAsync(GameId, "operator") is { Game: null, Unbought: null });
    }

    [Theory]
    [InlineData(GameAudience.Public, AccessDecision.DownloadLimit, 1)]
    [InlineData(GameAudience.Private, AccessDecision.NotFound, 0)]
    public async Task Exhausted_delivery_never_opens_checkout_or_exposes_a_private_game(
        GameAudience audience, AccessDecision expected, int usageReads)
    {
        var sale = new Sale();
        var fixture = new Fixture(audience, sale: sale);
        fixture.Entitlements.Value = new(WorkspaceId, true, Now.AddHours(1),
            Limits: new Dictionary<string, int?> { ["monthly_delivery_mb"] = 1 });
        fixture.Usage.Bytes = 1024 * 1024;
        var result = await fixture.Service.ReadToPlayAsync(GameId, "buyer");
        Assert.Equal(expected, result.Decision);
        Assert.Null(result.Game);
        Assert.Equal(usageReads, fixture.Usage.Reads);
        Assert.Equal(0, sale.Reads);

        // Its page says until when, so that nobody buys what they couldn't open this month.
        var page = await fixture.Service.ReadAsync(GameId, "buyer");
        Assert.Equal(AccessDecision.NotFound, page.Decision);
        Assert.Equal(audience == GameAudience.Public, page.Unbought is not null);
        Assert.NotNull(await fixture.Service.PlayReturnsAtAsync(page.Entitlement, "buyer", default));
        if (audience == GameAudience.Public)
        {
            fixture.Usage.Bytes--;
            var available = await fixture.Service.ReadToPlayAsync(GameId, "buyer");
            Assert.Equal(AccessDecision.NotFound, available.Decision);
            Assert.Null(available.Game);
        }
    }

    /// <summary>The game is for sale in Accounts' marketplace.</summary>
    private sealed class Sale
    {
        public Sale() => Purchases = new(
            new CommerceClient(new StubAccounts(request =>
            {
                if (request.RequestUri!.PathAndQuery == "/v1/commerce/offers?product=ayrport")
                    return StubAccounts.Json("""{"offers":[{"resource":"winter-pass","label":"Winter pass","kind":"sale","amount":500,"currency":"usd"}]}""");
                Assert.Equal("/v1/commerce/access", request.RequestUri!.AbsolutePath);
                Assert.Equal("""{"product":"ayrport","resource":"winter-pass","accountSub":"buyer"}""",
                    request.Content!.ReadAsStringAsync().Result);
                Reads++;
                return StubAccounts.Json(Granted ? """{"granted":true}""" : """{"granted":false}""");
            }).Transport, StubAccounts.App.Id),
            new AccountLinks(Options.Create(new AccountsOptions { Url = "https://account.example.test" }), StubAccounts.App),
            new Dictionary<string, string> { [GameId.ToString()] = "winter-pass" },
            new FixedClock(Now), NullLogger<Purchases>.Instance);

        public Purchases Purchases { get; }
        public bool Granted { get; set; }
        public int Reads { get; private set; }
    }

    [Fact]
    public async Task Unverified_catalog_offers_stay_locked_without_advertising_a_checkout()
    {
        var sale = new Sale();
        var locked = await sale.Purchases.UnboughtAsync([GameId], "buyer", default);
        Assert.Empty(locked[GameId].Url);
        Assert.Empty(locked[GameId].Offers);
        sale.Granted = true;
        Assert.Empty(await sale.Purchases.UnboughtAsync([GameId], "buyer", default));
        Assert.Equal(2, sale.Reads);
    }

    private sealed class Fixture
    {
        public readonly FakeEntitlements Entitlements = new();
        public readonly FakeMemberships Memberships = new();
        public readonly FakeGrants Grants = new();
        public readonly FakeUsage Usage = new();
        public readonly GameReadService Service;

        public Fixture(GameAudience audience, bool published = true, Sale? sale = null,
            IPlayerAdmission? admission = null, bool wasPublic = false, bool held = false, string kind = PublicationKinds.Game,
            OperatorOptions? operators = null)
        {
            var game = new GameDetails(
                new GameSnapshot(GameId, WorkspaceId, audience, published, true, held, wasPublic),
                "adventure", "An adventure", "Explore a world.", Kind: kind);
            Service = new GameReadService(new FakeGames(game), Grants, Entitlements, Memberships,
                new FakeMakers(), new FixedClock(Now), Usage, purchases: sale?.Purchases, admission: admission,
                operators: operators);
        }
    }

    private sealed class FakeGames(GameDetails game) : IGameRepository
    {
        public Task<GameDetails?> GetAsync(Guid gameId, CancellationToken cancellationToken = default,
            bool current = false) =>
            Task.FromResult<GameDetails?>(gameId == game.Access.Id ? game : null);

        public Task<IReadOnlyList<CatalogCandidate>> ListCatalogCandidatesAsync(string? viewer, CatalogOrder order,
            CatalogCursor? after, int take, CatalogSearch? search = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CatalogCandidate>>([]);

        public Task<GameReleaseNotes?> GetActiveReleaseNotesAsync(Guid gameId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<GameReleaseNotes?>(null);
    }

    private sealed class FakeGrants : IPlayGrantRepository
    {
        public PersonPlayGrant? Grant { get; set; }
        public int Reads { get; private set; }
        public Task<PersonPlayGrant?> GetAsync(Guid gameId, string subject, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult(Grant?.GameId == gameId && Grant.Subject == subject ? Grant : null);
        }
    }

    private sealed class FakeMemberships : IWorkspaceMemberships
    {
        public WorkspaceMembership? Value { get; set; }
        public int Reads { get; private set; }
        public Task<WorkspaceMembership?> GetAsync(
            string workspaceId, string subject, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult(Value?.WorkspaceId == workspaceId && Value.Subject == subject ? Value : null);
        }
    }

    private sealed class FakeEntitlements : IWorkspaceEntitlements
    {
        public PublishingEntitlement? Value { get; set; } = new(WorkspaceId, true, Now.AddHours(1));
        public Exception? Error { get; set; }
        public int Reads { get; private set; }
        public Task<PublishingEntitlement?> GetAsync(string workspaceId, CancellationToken cancellationToken = default)
        {
            Reads++;
            if (Error is not null)
                throw Error;
            return Task.FromResult(Value?.WorkspaceId == workspaceId ? Value : null);
        }
    }

    private sealed class FakeUsage : IWorkspaceDeliveryUsage
    {
        public long Bytes { get; set; }
        public int Reads { get; private set; }
        public Task<IReadOnlyDictionary<string, long>> GetManyAsync(IReadOnlyCollection<string> workspaceIds,
            CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult<IReadOnlyDictionary<string, long>>(
                workspaceIds.ToDictionary(id => id, _ => Bytes));
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
