using System.Data;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Tests.Application;

/// <summary>
/// The studio's game, publication, release activation (D5): access in the routes' order,
/// the publishing rules, the quota lock and the conflicts each route answers.
/// </summary>
public sealed class PublicationHandlersTests
{
    private const string Workspace = "ws_studio";
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeStudioGames store = new();
    private readonly FakeGames games = new();
    private readonly FakeReleases releases = new();
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly FakeMemberships memberships = new FakeMemberships()
        .With(Workspace, "editor", WorkspaceRole.Member).With(Workspace, "viewer", WorkspaceRole.Viewer);
    private readonly FakeEntitlements entitlements = new FakeEntitlements()
        .With(new PublishingEntitlement(Workspace, true, Now.AddDays(30)));
    private readonly FixedClock clock = new(Now);
    private readonly FakeWorkspaceDirectory directory = new();
    private readonly FakeLiveDetails live;
    private readonly FakeMakers makers = new();

    public PublicationHandlersTests() => live = new FakeLiveDetails(store);

    /// <summary>A game in the studio whose access snapshot (validated release, hidden) is as given.</summary>
    private EditableGame Game(GameAudience audience = GameAudience.Private, bool validated = true,
        bool published = false, bool hidden = false)
    {
        var game = store.Add(new EditableGame(Workspace, audience)
        {
            IsPublished = published, IsHidden = hidden, ActiveReleaseId = Guid.NewGuid()
        });
        games.With(new GameSnapshot(game.Id, Workspace, audience, published, validated, hidden));
        return game;
    }

    private static string Version(EditableGame game) => GameExpectation.From(game).Token(game.Id);

    private UpdateGameCommandHandler Update() =>
        new(store, games, memberships, entitlements, directory, makers, releases, live, unitOfWork, clock, ExampleLabels.Catalog);
    private SetPublicationCommandHandler Publication() =>
        new(store, games, memberships, entitlements, makers, releases, unitOfWork, clock, ExampleLabels.Catalog);
    private ActivateReleaseCommandHandler Activation() =>
        new(store, releases, memberships, entitlements, live, unitOfWork, clock);

    [Fact]
    public async Task The_studio_leaves_out_labels_that_the_operator_removed_so_what_it_reads_can_be_sent_back()
    {
        var game = Game(GameAudience.Public, published: true);
        game.Labels = ["genre:puzzle", "genre:gone"];
        var view = await new GetStudioGameQueryHandler(store, games, memberships, ExampleLabels.Catalog)
            .Handle(new GetStudioGameQuery("editor", Workspace, game.Id), CancellationToken.None);
        Assert.Equal(["genre:puzzle"], view.Value!.Labels);

        var saved = await Update().Handle(new UpdateGameCommand("editor", Workspace, game.Id, "A game", "About a game.",
            GameAudience.Public, view.Value.StateToken, view.Value.Labels), CancellationToken.None);
        Assert.Equal(StudioOutcome.Ok, saved.Outcome);
    }

    [Fact]
    public async Task The_studio_game_is_for_editors_of_its_own_workspace()
    {
        var game = Game(validated: true);
        var handler = new GetStudioGameQueryHandler(store, games, memberships, new CatalogOptions());

        var view = await handler.Handle(new GetStudioGameQuery("editor", Workspace, game.Id), CancellationToken.None);
        Assert.Equal(new StudioGameView(game.Id, Workspace, "a-game", "A game", "About a game.", GameAudience.Private,
            false, true, false, 1, game.ActiveReleaseId, [], "", [], false, GameDisplayModes.Wide, 1,
            Tags: []), view.Value);
        Assert.Equal(StudioOutcome.NotFound,
            (await handler.Handle(new GetStudioGameQuery("viewer", Workspace, game.Id), CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.NotFound,
            (await handler.Handle(new GetStudioGameQuery("editor", "ws_other", game.Id), CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.NotFound, (await handler.Handle(new GetStudioGameQuery("editor", Workspace,
            Guid.NewGuid()), CancellationToken.None)).Outcome);
        Assert.Equal([false, false, false, false], store.Finds);
    }

    [Fact]
    public void Game_details_need_a_title_a_short_description_and_an_audience()
    {
        var validator = new UpdateGameCommandValidator();
        var invalid = "Check the title, description and controls.";
        var valid = new UpdateGameCommand("editor", Workspace, Guid.NewGuid(), "Orbit", "", GameAudience.Team, null);
        Assert.Null(Validators.MessageOf(validator, valid));
        Assert.Null(Validators.MessageOf(validator, valid with { Title = $" {new string('t', 200)} " }));
        foreach (var request in new[]
                 {
                     valid with { Title = null }, valid with { Title = " " }, valid with { Title = new string('t', 201) },
                     valid with { Description = null }, valid with { Description = new string('d', 2001) },
                     valid with { Title = null, Description = null },
                     valid with { Controls = new string('c', 1001) }, valid with { InputDevices = ["joystick"] },
                     valid with { InputDevices = ["Keyboard"] }, valid with { DisplayMode = "square" },
                     valid with { DisplayMode = "" }
                 })
            Assert.Equal(invalid, Validators.MessageOf(validator, request));
        // One that is left out would take a live title offline.
        foreach (var audience in new[] { (GameAudience?)null, (GameAudience)9 })
            Assert.Equal("Choose who can open the title.",
                Validators.MessageOf(validator, valid with { Audience = audience }));
        Assert.Null(Validators.MessageOf(validator, valid with
        {
            Controls = $" {new string('c', 1000)} ", InputDevices = ["touch", "keyboard", "touch"],
            MobileFriendly = true, DisplayMode = "portrait"
        }));
        foreach (var mode in GameDisplayModes.All)
            Assert.Null(Validators.MessageOf(validator, valid with { DisplayMode = mode }));
    }

    [Fact]
    public async Task Labels_are_stored_in_the_operators_order_and_changing_them_is_a_new_revision()
    {
        var game = Game(GameAudience.Public, published: true);
        var command = new UpdateGameCommand("editor", Workspace, game.Id, "A game", "About a game.",
            GameAudience.Public, Version(game), ["multiplayer:false", "genre:word", "style:2d"]);

        var result = await Update().Handle(command, CancellationToken.None);

        Assert.Equal(["genre:word", "style:2d", "multiplayer:false"], result.Value!.Labels);
        Assert.Equal((2, true, 2), (game.MetadataRevision, game.IsPublished, game.LiveMetadataRevision));
        command = command with { StateToken = result.Value.StateToken };
        // The same labels in another order, or none given, change nothing.
        await Update().Handle(command with { Labels = ["style:2d", "genre:word", "multiplayer:false"] }, CancellationToken.None);
        await Update().Handle(command with { Labels = null }, CancellationToken.None);
        Assert.Equal((2, 1), (game.MetadataRevision, unitOfWork.Saved));
        await Update().Handle(command with { Labels = [] }, CancellationToken.None);
        Assert.Equal(3, game.MetadataRevision);
        Assert.Empty(game.Labels);
    }

    [Fact]
    public async Task Editing_a_public_listing_immediately_updates_the_details_players_see()
    {
        var game = Game(GameAudience.Public, published: true);

        var result = await Update().Handle(new UpdateGameCommand("editor", Workspace, game.Id, "  New title ",
            " Same. ", GameAudience.Public, Version(game)), CancellationToken.None);

        Assert.Equal(StudioOutcome.Ok, result.Outcome);
        Assert.Equal(("New title", "Same.", 2, true, Now), (game.Title, game.Description, game.MetadataRevision,
            game.IsPublished, game.UpdatedAt));
        Assert.Equal([game.Id], live.WentLive);
        Assert.Equal(2, result.Value!.LiveMetadataRevision);
        Assert.Equal([SaveConflict.Concurrency], unitOfWork.Handled);
        Assert.Equal([true], store.Finds);
    }

    [Fact]
    public async Task A_live_title_stays_live_when_it_opens_to_everyone()
    {
        directory.With(Workspace, "Moonlit", "Team");
        var team = Game(GameAudience.Team, published: true);
        await Update().Handle(new UpdateGameCommand("editor", Workspace, team.Id, "Renamed", "About a game.",
            GameAudience.Team, Version(team)), CancellationToken.None);
        Assert.Equal((2, true), (team.LiveMetadataRevision, team.IsPublished));

        var result = await Update().Handle(new UpdateGameCommand("editor", Workspace, team.Id, "Renamed",
            "About a game.", GameAudience.Public, Version(team)), CancellationToken.None);
        Assert.Equal((3, 3, true), (team.MetadataRevision, team.LiveMetadataRevision, team.IsPublished));
        Assert.Equal((GameAudience.Public, true), (result.Value!.Audience, result.Value.IsPublished));
        Assert.Equal((clock.GetUtcNow(), clock.GetUtcNow()), (team.PublishedAt, team.FirstPublishedAt));
        Assert.Equal([team.Id, team.Id], live.WentLive);
    }

    [Theory]
    [InlineData(GameAudience.People, GameAudience.Unlisted, true)]
    [InlineData(GameAudience.Unlisted, GameAudience.Public, true)]
    [InlineData(GameAudience.Public, GameAudience.Unlisted, false)]
    [InlineData(GameAudience.Unlisted, GameAudience.People, false)]
    public async Task Opening_a_live_title_to_more_people_needs_a_handle_and_closing_it_does_not(
        GameAudience from, GameAudience to, bool needsHandle)
    {
        var game = Game(from, published: true);
        makers.Refusal = new RuleException(409, "Choose a handle.");
        var change = new UpdateGameCommand("editor", Workspace, game.Id, game.Title, game.Description, to, Version(game));
        if (needsHandle)
        {
            await Assert.ThrowsAsync<RuleException>(() => Update().Handle(change, CancellationToken.None));
            Assert.Equal((from, true), (game.Audience, game.IsPublished));
            makers.Refusal = null;
        }
        var result = await Update().Handle(change, CancellationToken.None);
        Assert.Equal((to, true), (result.Value!.Audience, result.Value.IsPublished));
    }

    [Fact]
    public async Task Changing_a_public_game_to_private_takes_it_offline_even_after_switching_to_team()
    {
        directory.With(Workspace, "Moonlit", "Team");
        var game = Game(GameAudience.Public, published: true);
        var details = new UpdateGameCommand("editor", Workspace, game.Id, game.Title, game.Description,
            GameAudience.Private, Version(game));

        var hidden = await Update().Handle(details, CancellationToken.None);
        Assert.Equal(StudioOutcome.Ok, hidden.Outcome);
        Assert.Equal((GameAudience.Private, false), (hidden.Value!.Audience, hidden.Value.IsPublished));
        Assert.False(game.IsPublished);

        var team = await Update().Handle(details with
            { Audience = GameAudience.Team, StateToken = hidden.Value.StateToken }, CancellationToken.None);
        Assert.Equal(StudioOutcome.Ok, team.Outcome);
        Assert.Equal((GameAudience.Team, false), (team.Value!.Audience, team.Value.IsPublished));
        Assert.False(game.IsPublished);
        Assert.Equal([game.Id, game.Id], live.WentLive);
    }

    [Theory]
    [InlineData("Personal")]
    [InlineData(null)]
    public async Task A_team_audience_requires_a_confirmed_team_workspace(string? kind)
    {
        if (kind is not null)
            directory.With(Workspace, "Ada", kind);
        var game = Game();
        var details = new UpdateGameCommand("editor", Workspace, game.Id, "Changed", game.Description,
            GameAudience.Team, Version(game));

        var result = await Update().Handle(details, CancellationToken.None);
        Assert.Equal(StudioOutcome.TeamRequired, result.Outcome);
        Assert.Equal(GameAudience.Private, game.Audience);
        Assert.Equal("A game", game.Title);
        Assert.Equal(0, unitOfWork.Saved);
        Assert.Empty(live.WentLive);
    }

    [Fact]
    public async Task Page_details_create_a_revision_while_display_settings_do_not()
    {
        var game = Game(GameAudience.Public, published: true);
        var command = new UpdateGameCommand("editor", Workspace, game.Id, "A game", "About a game.",
            GameAudience.Public, Version(game));

        var result = await Update().Handle(command with
        {
            Controls = "  Arrow keys move.\nSpace jumps. ", InputDevices = ["touch", "keyboard", "touch"],
            MobileFriendly = true
        }, CancellationToken.None);
        Assert.Equal(("Arrow keys move.\nSpace jumps.", true, 2),
            (game.Controls, game.MobileFriendly, game.MetadataRevision));
        Assert.Equal(["keyboard", "touch"], game.InputDevices);
        Assert.Equal(["keyboard", "touch"], result.Value!.InputDevices);

        // Leaving them out keeps them; the display setting alone is saved without a new revision.
        result = await Update().Handle(command with
            { DisplayMode = "portrait", StateToken = result.Value.StateToken }, CancellationToken.None);
        Assert.Equal(("portrait", 2, 2), (game.DisplayMode, game.MetadataRevision, unitOfWork.Saved));
        Assert.Equal("portrait", result.Value!.DisplayMode);
        Assert.Equal("Arrow keys move.\nSpace jumps.", game.Controls);
        command = command with { StateToken = result.Value.StateToken };
        await Update().Handle(command, CancellationToken.None);
        Assert.Equal(2, unitOfWork.Saved);
        Assert.Equal([game.Id], live.WentLive);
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
    public async Task A_support_link_is_a_listing_detail_like_any_other()
    {
        var game = Game();
        var command = new UpdateGameCommand("editor", Workspace, game.Id, "A game", "About a game.",
            GameAudience.Private, Version(game), SupportUrl: " https://ko-fi.com/ada ");
        var saved = await Update().Handle(command, CancellationToken.None);
        Assert.Equal(("https://ko-fi.com/ada", 2), (saved.Value!.SupportUrl, saved.Value.MetadataRevision));

        // Leaving it out keeps it; empty takes it away.
        command = command with { Title = "Another", SupportUrl = null, StateToken = saved.Value.StateToken };
        saved = await Update().Handle(command, CancellationToken.None);
        Assert.Equal("https://ko-fi.com/ada", saved.Value!.SupportUrl);
        command = command with { SupportUrl = "", StateToken = saved.Value.StateToken };
        Assert.Equal("", (await Update().Handle(command, CancellationToken.None)).Value!.SupportUrl);

        var refused = new UpdateGameCommandValidator().Validate(command with { SupportUrl = "http://ko-fi.com" });
        Assert.Contains("https", Assert.Single(refused.Errors).ErrorMessage);
    }

    [Theory]
    [InlineData("  ", "")]
    [InlineData(" #FFB224 ", "#ffb224")]
    [InlineData("#fb2", null)]
    [InlineData("ffb2240", null)]
    [InlineData("#ffb22g", null)]
    [InlineData("#fff;}*{", null)]
    public void A_color_is_six_digits(string typed, string? stored) => Assert.Equal(stored, TitleColor.Read(typed));

    [Fact]
    public async Task A_color_is_a_listing_detail_like_any_other()
    {
        var game = Game();
        var command = new UpdateGameCommand("editor", Workspace, game.Id, "A game", "About a game.",
            GameAudience.Private, Version(game), Color: "#FFB224");
        var saved = await Update().Handle(command, CancellationToken.None);
        Assert.Equal(("#ffb224", 2), (saved.Value!.Color, saved.Value.MetadataRevision));

        // Leaving it out keeps it; empty takes it away.
        command = command with { Title = "Another", Color = null, StateToken = saved.Value.StateToken };
        saved = await Update().Handle(command, CancellationToken.None);
        Assert.Equal("#ffb224", saved.Value!.Color);
        command = command with { Color = "", StateToken = saved.Value.StateToken };
        Assert.Equal("", (await Update().Handle(command, CancellationToken.None)).Value!.Color);

        var refused = new UpdateGameCommandValidator().Validate(command with { Color = "orange" });
        Assert.Contains("six digits", Assert.Single(refused.Errors).ErrorMessage);
    }

    [Fact]
    public async Task Moving_a_team_game_to_people_keeps_it_published_and_an_unchanged_game_is_not_written()
    {
        var game = Game(GameAudience.Team, published: true);
        await Update().Handle(new UpdateGameCommand("editor", Workspace, game.Id, "A game", "About a game.",
            GameAudience.People, Version(game)), CancellationToken.None);
        Assert.True(game.IsPublished);
        Assert.Equal(2, game.MetadataRevision);

        await Update().Handle(new UpdateGameCommand("editor", Workspace, game.Id, "A game", "About a game.",
            GameAudience.People, Version(game)), CancellationToken.None);
        Assert.Equal(2, game.MetadataRevision);
        Assert.Equal(1, unitOfWork.Saved);
    }

    [Fact]
    public async Task Editing_needs_a_publishing_editor_and_a_concurrent_change_is_a_conflict()
    {
        var game = Game();
        var command = new UpdateGameCommand("editor", Workspace, game.Id, "Changed", "", GameAudience.Private,
            Version(game));

        Assert.Equal(StudioOutcome.NotFound, (await Update().Handle(command with { Subject = "stranger" },
            CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.Forbidden, (await Update().Handle(command with { Subject = "viewer" },
            CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.NotFound, (await Update().Handle(command with { WorkspaceId = "ws_other" },
            CancellationToken.None)).Outcome);
        game.IsHidden = true;
        Assert.Equal(StudioOutcome.Hidden, (await Update().Handle(command, CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.Forbidden, (await Update().Handle(command with { Subject = "viewer" },
            CancellationToken.None)).Outcome);
        game.IsHidden = false;
        entitlements.With(new PublishingEntitlement(Workspace, true, Now));
        Assert.Equal(StudioOutcome.PublisherOffline, (await Update().Handle(command, CancellationToken.None)).Outcome);
        Assert.Equal("A game", game.Title);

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

    private static PublicationTarget Target(EditableGame game) =>
        new(game.MetadataRevision, game.LiveMetadataRevision, game.Audience, game.ActiveReleaseId);

    [Fact]
    public async Task A_reviewed_withdrawal_cannot_take_another_editors_release_offline()
    {
        var game = Game(GameAudience.Public, published: true);
        var reviewed = Target(game) with { StateToken = GameExpectation.From(game).Token(game.Id) };
        game.ActiveReleaseId = Guid.NewGuid();
        var request = new SetPublicationCommand("editor", Workspace, game.Id, false, Target: reviewed);
        Assert.Equal(StudioOutcome.Conflict, (await Publication().Handle(request, default)).Outcome);
        var mismatched = request with { Target = reviewed with { ActiveReleaseId = game.ActiveReleaseId } };
        Assert.Equal(StudioOutcome.Conflict, (await Publication().Handle(mismatched, default)).Outcome);
        Assert.True(game.IsPublished);
        Assert.Equal(0, unitOfWork.Saved);
    }

    [Fact]
    public async Task Publishing_needs_the_editor_reviewed_listing_and_build()
    {
        var game = Game(GameAudience.Public);
        var expected = Target(game);
        foreach (var target in new PublicationTarget?[]
                 {
                     null, expected with { ActiveReleaseId = Guid.NewGuid() }, expected with { Audience = GameAudience.Team },
                     expected with { Revision = null }, expected with { LiveRevision = 3 }
                 })
        {
            var command = new SetPublicationCommand("editor", Workspace, game.Id, true, Target: target);
            Assert.Equal(StudioOutcome.Conflict, (await Publication().Handle(command, CancellationToken.None)).Outcome);
        }
        Assert.False(game.IsPublished);
        Assert.Equal(0, unitOfWork.Saved);
    }

    [Fact]
    public async Task Publishing_requires_an_audience_a_validated_release_and_not_hidden()
    {
        async Task<StudioOutcome> Publish(EditableGame game) =>
            (await Publication().Handle(new SetPublicationCommand("editor", Workspace, game.Id, true, Target: Target(game)),
                CancellationToken.None)).Outcome;

        Assert.Equal(StudioOutcome.AudienceRequired, await Publish(Game()));
        Assert.Equal(StudioOutcome.ReleaseRequired, await Publish(Game(GameAudience.Team, validated: false)));
        Assert.Equal(StudioOutcome.Hidden, await Publish(Game(GameAudience.Team, hidden: true)));
        Assert.Equal(StudioOutcome.ReleaseRequired, await Publish(Game(GameAudience.Public, validated: false)));
        Assert.Equal(0, unitOfWork.Saved);

        var ready = Game(GameAudience.Public);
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
        var game = Game(GameAudience.Team);
        Assert.Equal(StudioOutcome.NotFound, (await Publication().Handle(
            new SetPublicationCommand("viewer", Workspace, game.Id, false), CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.NotFound, (await Publication().Handle(
            new SetPublicationCommand("stranger", Workspace, game.Id, true), CancellationToken.None)).Outcome);
        Assert.Equal(0, entitlements.Reads);

        entitlements.With(new PublishingEntitlement(Workspace, false, Now.AddDays(1)));
        Assert.Equal(StudioOutcome.PublisherOffline, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, game.Id, true, Target: Target(game)), CancellationToken.None)).Outcome);
        // Unpublishing needs no publishing right.
        game.IsPublished = true;
        Assert.Equal(StudioOutcome.Ok, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, game.Id, false), CancellationToken.None)).Outcome);
        Assert.False(game.IsPublished);
        Assert.Equal(1, entitlements.Reads);
    }

    [Fact]
    public async Task The_published_games_limit_is_counted_under_the_workspace_quota_lock()
    {
        entitlements.With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
            Limits: new Dictionary<string, int?> { ["published_games"] = 2 }));
        var game = Game(GameAudience.Team);
        store.Published = 2;

        var full = await Publication().Handle(new SetPublicationCommand("editor", Workspace, game.Id, true, Target: Target(game)),
            CancellationToken.None);

        Assert.Equal(StudioOutcome.PublishedGameLimit, full.Outcome);
        Assert.False(game.IsPublished);
        Assert.Equal([IsolationLevel.ReadCommitted], unitOfWork.Transactions);
        Assert.Equal([Workspace], store.QuotaLocks);
        Assert.Equal(0, unitOfWork.Committed);

        store.Published = 1;
        Assert.Equal(StudioOutcome.Ok, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, game.Id, true, Target: Target(game)), CancellationToken.None)).Outcome);
        Assert.Equal(1, unitOfWork.Committed);

        // Already published: nothing new counts against the limit.
        Assert.Equal(StudioOutcome.Ok, (await Publication().Handle(
            new SetPublicationCommand("editor", Workspace, game.Id, true, Target: Target(game)), CancellationToken.None)).Outcome);
        Assert.Equal(2, unitOfWork.Transactions.Count);
    }

    [Fact]
    public async Task A_concurrent_change_or_publication_is_a_conflict_of_its_own()
    {
        entitlements.With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
            Limits: new Dictionary<string, int?> { ["published_games"] = 5 }));
        var game = Game(GameAudience.Team);
        var publish = new SetPublicationCommand("editor", Workspace, game.Id, true, Target: Target(game));

        unitOfWork.Saves.Enqueue(new SaveResult(SaveConflict.Concurrency));
        Assert.Equal(StudioOutcome.Conflict, (await Publication().Handle(publish, CancellationToken.None)).Outcome);
        game.IsPublished = false;
        unitOfWork.Saves.Enqueue(new SaveResult(SaveConflict.SerializationFailure));
        Assert.Equal(StudioOutcome.PublicationConflict,
            (await Publication().Handle(publish, CancellationToken.None)).Outcome);
        // Each request reads the row afresh; here the same object stands in for it.
        game.IsPublished = false;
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
        var game = Game(GameAudience.Team);
        var previous = game.ActiveReleaseId;
        var release = new EditableRelease(game.Id);
        releases.Releases.Add(release);

        var result = await Activation().Handle(new ActivateReleaseCommand("editor", Workspace, game.Id, release.Id),
            CancellationToken.None);

        Assert.Equal(new ActiveReleaseView(game.Id, release.Id, false, false), result.Value);
        Assert.Equal(release.Id, game.ActiveReleaseId);
        // In one transaction: the release claimed before the game's row is written, the previous one's clock started.
        Assert.Equal([(game.Id, release.Id)], releases.Claims);
        Assert.Equal([(previous!.Value, Now)], releases.Deactivations);
        Assert.Equal([IsolationLevel.ReadCommitted], unitOfWork.Transactions);
        Assert.Equal((1, 1), (unitOfWork.Saved, unitOfWork.Committed));

        // The same release again: saved, but no clock starts.
        await Activation().Handle(new ActivateReleaseCommand("editor", Workspace, game.Id, release.Id),
            CancellationToken.None);
        Assert.Single(releases.Deactivations);
    }

    /// <summary>The Terms allow mature themes in games and stories only, and a title has one label for all its versions.</summary>
    [Theory]
    [InlineData("play", "game", true)]
    [InlineData("read", "story", true)]
    [InlineData("read", "poem", false)]
    [InlineData("view", "graphic", false)]
    [InlineData("listen", "music", false)]
    [InlineData("explore", null, false)]
    public async Task Only_games_and_stories_are_published_with_mature_themes(string action, string? category, bool allowed)
    {
        EditableRelease Release(EditableGame game, string action, string? category)
        {
            var release = new EditableRelease(game.Id)
            {
                ArtifactJson = new ArtifactProfile(action, category is null ? [] : [category], [], [], []).ToJson()
            };
            releases.Releases.Add(release);
            return release;
        }
        var mature = new ContentRating(ContentRating.Mature, "Violence");
        var expected = allowed ? StudioOutcome.Ok : StudioOutcome.GeneralOnly;

        // Publishing a title that has the label.
        var draft = Game(GameAudience.Public);
        draft.Rating = mature;
        draft.ActiveReleaseId = Release(draft, action, category).Id;
        Assert.Equal(expected, (await Publication().Handle(new SetPublicationCommand("editor", Workspace, draft.Id, true,
            GameExpectation.From(draft)), CancellationToken.None)).Outcome);
        Assert.Equal(allowed, draft.IsPublished);

        // Giving it to a title that is published.
        var live = Game(GameAudience.Public, published: true);
        live.ActiveReleaseId = Release(live, action, category).Id;
        var label = new UpdateGameCommand("editor", Workspace, live.Id, "A game", "About a game.", GameAudience.Public,
            Version(live), Rating: mature);
        Assert.Equal(expected, (await Update().Handle(label, CancellationToken.None)).Outcome);
        Assert.Equal(allowed, live.Rating.IsMature);

        // Making another version the one that players get.
        var story = Game(GameAudience.Public, published: true);
        story.Rating = mature;
        story.ActiveReleaseId = Release(story, "read", "story").Id;
        var next = Release(story, action, category).Id;
        Assert.Equal(expected, (await Activation().Handle(new ActivateReleaseCommand("editor", Workspace, story.Id, next),
            CancellationToken.None)).Outcome);
        Assert.Equal(allowed, story.ActiveReleaseId == next);
    }

    [Fact]
    public async Task A_release_the_retention_policy_removed_meanwhile_is_not_found_and_nothing_changes()
    {
        var game = Game(GameAudience.Team);
        var previous = game.ActiveReleaseId;
        var release = new EditableRelease(game.Id);
        releases.Releases.Add(release);
        releases.ClaimsFail = true;

        var result = await Activation().Handle(new ActivateReleaseCommand("editor", Workspace, game.Id, release.Id),
            CancellationToken.None);

        Assert.Equal(StudioOutcome.ReleaseNotFound, result.Outcome);
        Assert.Equal(previous, game.ActiveReleaseId);
        Assert.Equal((0, 0), (unitOfWork.Saved, unitOfWork.Committed));
        Assert.Empty(releases.Deactivations);
    }

    [Fact]
    public async Task Activation_checks_access_then_hiding_and_release_validation()
    {
        var game = Game(GameAudience.Public, hidden: true);
        var release = new EditableRelease(game.Id);
        var invalid = new EditableRelease(game.Id, validated: false);
        releases.Releases.AddRange([release, invalid]);
        Task<StudioResult<ActiveReleaseView>> Activate(string? subject, Guid releaseId) =>
            Activation().Handle(new ActivateReleaseCommand(subject, Workspace, game.Id, releaseId), CancellationToken.None);

        Assert.Equal(StudioOutcome.NotFound, (await Activate(null, release.Id)).Outcome);
        Assert.Equal(StudioOutcome.NotFound, (await Activate("stranger", release.Id)).Outcome);
        Assert.Equal(StudioOutcome.Forbidden, (await Activate("viewer", release.Id)).Outcome);
        Assert.Equal(StudioOutcome.Hidden, (await Activate("editor", Guid.NewGuid())).Outcome);
        game.IsHidden = false;
        Assert.Equal(StudioOutcome.ReleaseNotFound, (await Activate("editor", Guid.NewGuid())).Outcome);
        Assert.Equal(StudioOutcome.ReleaseNotFound, (await Activate("editor", invalid.Id)).Outcome);
        Assert.Equal(0, unitOfWork.Saved);
        var activated = await Activate("editor", release.Id);
        Assert.Equal(StudioOutcome.Ok, activated.Outcome);
        Assert.False(activated.Value!.IsPublished);
        Assert.Equal([game.Id], live.WentLive);

        unitOfWork.Saves.Enqueue(new SaveResult(SaveConflict.Concurrency));
        Assert.Equal(StudioOutcome.Conflict, (await Activate("editor", release.Id)).Outcome);
    }

    [Fact]
    public async Task A_stale_listing_cannot_be_edited_published_or_switched_to_another_release()
    {
        var game = Game(GameAudience.Public);
        var release = new EditableRelease(game.Id);
        releases.Releases.Add(release);
        game.UpdatedAt = Now.AddTicks(9);
        var expected = GameExpectation.From(await StudioGameView.OfAsync(game, games, new CatalogLabels(), CancellationToken.None));
        game.UpdatedAt = Now;
        Assert.True(expected.Matches(game)); // A read through PostgreSQL loses sub-microsecond precision.
        game.UpdatedAt = Now.AddTicks(TimeSpan.TicksPerMicrosecond);

        var edit = new UpdateGameCommand("editor", Workspace, game.Id, "Stale title", "Old details",
            GameAudience.Public, expected.Token(game.Id));
        var publish = new SetPublicationCommand("editor", Workspace, game.Id, true, expected);
        var activate = new ActivateReleaseCommand("editor", Workspace, game.Id, release.Id, expected);
        Assert.Equal(StudioOutcome.Conflict, (await Update().Handle(edit, CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.Conflict, (await Publication().Handle(publish, CancellationToken.None)).Outcome);
        Assert.Equal(StudioOutcome.Conflict, (await Activation().Handle(activate, CancellationToken.None)).Outcome);
        Assert.Equal("A game", game.Title);
        Assert.False(game.IsPublished);
        Assert.Equal(expected.ActiveReleaseId, game.ActiveReleaseId);
        Assert.Equal(0, unitOfWork.Saved);
        Assert.Empty(releases.Claims);
        Assert.Empty(live.WentLive);
    }

    [Fact]
    public async Task Switching_a_published_game_to_a_validated_release_brings_the_latest_details_live()
    {
        var game = Game(GameAudience.Public, published: true);
        game.MetadataRevision = 3;
        game.LiveMetadataRevision = 2;
        var release = new EditableRelease(game.Id);
        releases.Releases.Add(release);

        var result = await Activation().Handle(new ActivateReleaseCommand("editor", Workspace, game.Id,
            release.Id), CancellationToken.None);

        Assert.Equal(new ActiveReleaseView(game.Id, release.Id, true, false), result.Value);
        Assert.Equal((release.Id, 3), (game.ActiveReleaseId, game.LiveMetadataRevision));
        Assert.Equal([game.Id], live.WentLive);
    }

    private sealed class FakeRetirement : IGameRetirement
    {
        public List<(Guid, DateTimeOffset)> Retired { get; } = [];
        public bool AlreadyRetired { get; set; }

        public Task<bool> RetireAsync(Guid gameId, DateTimeOffset now, CancellationToken ct = default)
        {
            if (AlreadyRetired) return Task.FromResult(false);
            Retired.Add((gameId, now));
            return Task.FromResult(true);
        }
    }

    [Fact]
    public async Task Only_an_owner_or_admin_deletes_a_game_that_isnt_hidden_by_typing_its_slug()
    {
        memberships.With(Workspace, "owner", WorkspaceRole.Owner).With(Workspace, "admin", WorkspaceRole.Admin)
            .With("ws_other", "owner", WorkspaceRole.Owner);
        var game = Game();
        var hidden = Game(hidden: true);
        var retirement = new FakeRetirement();
        var handler = new DeleteGameCommandHandler(memberships, store, retirement, clock);
        Task<GameDeletionOutcome> Delete(string? subject, Guid id, string? confirm, string workspace = Workspace) =>
            handler.Handle(new DeleteGameCommand(subject, workspace, id, confirm), CancellationToken.None);

        Assert.Equal(GameDeletionOutcome.NotFound, await Delete(null, game.Id, "a-game"));
        Assert.Equal(GameDeletionOutcome.NotFound, await Delete("stranger", game.Id, "a-game"));
        Assert.Equal(GameDeletionOutcome.NotFound, await Delete("viewer", game.Id, "a-game"));
        Assert.Equal(GameDeletionOutcome.NotFound, await Delete("owner", game.Id, "a-game", "ws_other"));
        Assert.Equal(GameDeletionOutcome.NotFound, await Delete("owner", Guid.NewGuid(), "a-game"));
        Assert.Equal(GameDeletionOutcome.RoleNotAllowed, await Delete("editor", game.Id, "a-game"));
        Assert.Equal(GameDeletionOutcome.Hidden, await Delete("owner", hidden.Id, "a-game"));
        Assert.Equal(GameDeletionOutcome.ConfirmationMismatch, await Delete("admin", game.Id, null));
        Assert.Equal(GameDeletionOutcome.ConfirmationMismatch, await Delete("admin", game.Id, "A-Game"));
        Assert.Empty(retirement.Retired);

        Assert.Equal(GameDeletionOutcome.Deleted, await Delete("admin", game.Id, " a-game "));
        Assert.Equal([(game.Id, Now)], retirement.Retired);
        // Retired concurrently by another request: not found.
        retirement.AlreadyRetired = true;
        Assert.Equal(GameDeletionOutcome.NotFound, await Delete("owner", game.Id, "a-game"));
        // No publishing right needed: a workspace whose plan ended can still take its games down.
        Assert.Equal(0, entitlements.Reads);
    }
}
