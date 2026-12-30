using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Tests.Application;

/// <summary>Drafts in the studio, a game's card and the catalog (D5): the handlers' rules and the validators' answers.</summary>
public sealed class GameHandlersTests
{
    private const string Workspace = "ws_studio";
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private const string InvalidGame = "Check the title, slug and description.";
    private readonly FakeWorkspaceDirectory directory = new FakeWorkspaceDirectory().With(Workspace, "Moonlit Studio");

    private static CreateGameCommand Create(string workspace = Workspace, string slug = "orbit", string title = "Orbit",
        string description = "") => new("editor", workspace, slug, title, description);

    [Fact]
    public void A_draft_needs_a_workspace_a_slug_a_title_and_a_short_description()
    {
        var validator = new CreateGameCommandValidator();
        Assert.Null(Validators.MessageOf(validator, Create()));
        Assert.Null(Validators.MessageOf(validator, Create() with { Slug = null }));
        Assert.Null(Validators.MessageOf(validator, Create(slug: "a-b-1", title: $"  {new string('t', 200)}  ",
            description: new string('d', 2000))));
        foreach (var invalid in new[]
                 {
                     Create(workspace: " "), Create(workspace: new string('w', 65)), Create(slug: ""),
                     Create(slug: "Orbit"), Create(slug: "orbit-"), Create(slug: new string('s', 121)),
                     Create(title: "  "), Create(title: new string('t', 201)), Create(description: new string('d', 2001)),
                     Create(slug: "", title: "", description: new string('d', 2001))
                 })
            Assert.Equal(InvalidGame, Validators.MessageOf(validator, invalid));
    }

    [Fact]
    public async Task A_draft_is_private_trimmed_and_counted_against_the_games_limit()
    {
        var drafts = new FakeDrafts();
        var memberships = new FakeMemberships().With(Workspace, "editor", WorkspaceRole.Member);
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
            Limits: new Dictionary<string, int?> { ["games"] = 7 }));
        var handler = new CreateGameCommandHandler(drafts, entitlements, memberships, new FakeMakers(), new FakeWorkspaceDirectory(),
            new FixedClock(Now), ExampleLabels.Catalog);

        var result = await handler.Handle(Create(title: "  Orbit  ", description: "  Fly.  ") with
        {
            Labels = ["multiplayer:false", "genre:arcade"]
        }, CancellationToken.None);

        Assert.Equal(DraftCreationDecision.Created, result.Decision);
        var (draft, limit) = Assert.Single(drafts.Created);
        Assert.Equal(7, limit);
        Assert.Same(draft, result.Game);
        Assert.Equal(new GameDraft(draft.Id, Workspace, "orbit", "Orbit", "Fly.", GameAudience.Private, Now),
            draft with { Labels = null, Tags = null });
        Assert.Empty(draft.Tags!);
        Assert.Equal(["genre:arcade", "multiplayer:false"], draft.Labels);
        await Assert.ThrowsAsync<ProblemException>(() =>
            handler.Handle(Create() with { Labels = ["genre:unheard-of"] }, CancellationToken.None));
    }

    [Theory]
    [InlineData(DraftCreationDecision.QuotaExceeded)]
    [InlineData(DraftCreationDecision.SlugConflict)]
    [InlineData(DraftCreationDecision.CreateConflict)]
    public async Task The_store_decides_the_limit_and_conflicts(DraftCreationDecision decision)
    {
        var handler = new CreateGameCommandHandler(new FakeDrafts { Answer = decision },
            new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1))),
            new FakeMemberships().With(Workspace, "editor", WorkspaceRole.Owner), new FakeMakers(), new FakeWorkspaceDirectory(),
            new FixedClock(Now), ExampleLabels.Catalog);

        var result = await handler.Handle(Create(), CancellationToken.None);

        Assert.Equal(decision, result.Decision);
        Assert.Null(result.Game);
    }

    [Fact]
    public async Task Only_a_publishing_editor_creates_drafts()
    {
        var drafts = new FakeDrafts();
        var memberships = new FakeMemberships().With(Workspace, "viewer", WorkspaceRole.Viewer)
            .With(Workspace, "editor", WorkspaceRole.Admin);
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now));
        var handler = new CreateGameCommandHandler(drafts, entitlements, memberships, new FakeMakers(), new FakeWorkspaceDirectory(),
            new FixedClock(Now), ExampleLabels.Catalog);

        Assert.Equal(DraftCreationDecision.SignInRequired,
            (await handler.Handle(Create() with { Subject = null }, CancellationToken.None)).Decision);
        Assert.Equal(0, memberships.Reads);
        Assert.Equal(DraftCreationDecision.NotFound,
            (await handler.Handle(Create() with { Subject = "stranger" }, CancellationToken.None)).Decision);
        Assert.Equal(DraftCreationDecision.Forbidden,
            (await handler.Handle(Create() with { Subject = "viewer" }, CancellationToken.None)).Decision);
        // PaidThrough is exclusive: a right that ends now no longer publishes.
        Assert.Equal(DraftCreationDecision.PublisherOffline,
            (await handler.Handle(Create(), CancellationToken.None)).Decision);
        Assert.Empty(drafts.Created);
        // Membership and the publishing right are both read for every signed-in caller, in that order.
        Assert.Equal(3, memberships.Reads);
        Assert.Equal(3, entitlements.Reads);

        entitlements.Error = new InvalidOperationException("control plane down");
        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(Create(), CancellationToken.None));
    }

    [Fact]
    public async Task The_studio_game_list_is_for_editors_only()
    {
        var drafts = new FakeDrafts();
        var memberships = new FakeMemberships().With(Workspace, "viewer", WorkspaceRole.Viewer)
            .With(Workspace, "editor", WorkspaceRole.Member);
        var handler = new ListWorkspaceGamesQueryHandler(drafts, memberships);
        var pages = new PageWorkspaceGamesQueryHandler(drafts, memberships);

        Assert.Equal(drafts.List, await handler.Handle(new ListWorkspaceGamesQuery("editor", Workspace),
            CancellationToken.None));
        Assert.Null(await handler.Handle(new ListWorkspaceGamesQuery("viewer", Workspace), CancellationToken.None));
        Assert.Null(await handler.Handle(new ListWorkspaceGamesQuery("stranger", Workspace), CancellationToken.None));
        Assert.Null(await handler.Handle(new ListWorkspaceGamesQuery(null, Workspace), CancellationToken.None));
        Assert.Equal(1, drafts.Lists);

        var asked = new PageWorkspaceGamesQuery("editor", Workspace, " Sea  shore ", "poem", "Offline", "Team", "after", 3, 20);
        Assert.NotNull(await pages.Handle(asked, CancellationToken.None));
        var (filter, cursor, page, limit) = Assert.Single(drafts.Pages);
        Assert.Equal(["Sea", "shore"], filter.Words);
        Assert.Equal(("poem", TitleState.Offline, GameAudience.Team, "after", 3, 20),
            (filter.Kind, filter.State, filter.Audience, cursor, page, limit));
        foreach (var subject in new[] { "viewer", "stranger", null })
            Assert.Null(await pages.Handle(asked with { Subject = subject }, CancellationToken.None));
        Assert.Single(drafts.Pages);
    }

    [Fact]
    public void The_studio_game_list_refuses_a_filter_it_does_not_know()
    {
        var validator = new PageWorkspaceGamesQueryValidator();
        var all = new PageWorkspaceGamesQuery("editor", Workspace);
        Assert.Null(Validators.MessageOf(validator, all));
        Assert.Null(Validators.MessageOf(validator, all with { Query = new string('a', 100), Kind = "track", State = "Draft", Audience = "Private" }));
        Assert.Equal("Search for at most 100 characters.", Validators.MessageOf(validator, all with { Query = new string('a', 101) }));
        Assert.Equal("Use the kind game, story, poem, image or track.", Validators.MessageOf(validator, all with { Kind = "film" }));
        foreach (var state in new[] { "", "1", "Live" })
            Assert.Equal("Use the state Draft, Published, Offline, Hidden.", Validators.MessageOf(validator, all with { State = state }));
        Assert.Equal("Use the audience Private, People, Team, Unlisted, Public.",
            Validators.MessageOf(validator, all with { Audience = "4" }));
        Assert.Null(Validators.MessageOf(validator, all with { Page = 100_000 }));
        foreach (var page in new[] { 0, 100_001 })
            Assert.Equal("Use a page from 1 to 100000.", Validators.MessageOf(validator, all with { Page = page }));
        Assert.Equal("Use a page or a cursor, not both.",
            Validators.MessageOf(validator, all with { Page = 1, Cursor = "after" }));
    }

    [Fact]
    public void A_catalog_page_continues_after_a_cursor_that_a_list_answered()
    {
        var validator = new ListCatalogQueryValidator(ExampleLabels.Catalog);
        var cursor = new CatalogCursor(7, Now, Guid.NewGuid());
        Assert.Equal(cursor, CatalogCursor.Parse(cursor.ToString()));
        foreach (var known in new[] { null, cursor.ToString() })
            Assert.Null(Validators.MessageOf(validator, new ListCatalogQuery(null, known)));
        foreach (var unknown in new[] { "", "1", "-1.2.3", "7.9223372036854775807." + Guid.Empty.ToString("N"), new string('1', 90) })
            Assert.Equal("This cursor is not one from an earlier page.",
                Validators.MessageOf(validator, new ListCatalogQuery(null, unknown)));
        Assert.Null(Validators.MessageOf(validator, new ListCatalogQuery(null, null, new string('a', 100))));
        Assert.Equal("Search for at most 100 characters.",
            Validators.MessageOf(validator, new ListCatalogQuery(null, null, new string('a', 101))));
    }

    [Fact]
    public void A_catalog_sort_and_phone_filter_are_known_values()
    {
        var validator = new ListCatalogQueryValidator(ExampleLabels.Catalog);
        foreach (var sort in new[] { null, "popular", "new", "updated", "top" })
            Assert.Null(Validators.MessageOf(validator, new ListCatalogQuery(null, Sort: sort)));
        foreach (var sort in new[] { "", "Top", "rating" })
            Assert.Equal("Sort by popular, new, updated or top.",
                Validators.MessageOf(validator, new ListCatalogQuery(null, Sort: sort)));
        foreach (var mobile in new[] { null, "true", "false" })
            Assert.Null(Validators.MessageOf(validator, new ListCatalogQuery(null, Mobile: mobile)));
        Assert.Equal("mobile must be true or false.",
            Validators.MessageOf(validator, new ListCatalogQuery(null, Mobile: "1")));
        Assert.Null(Validators.MessageOf(validator, new ListCatalogQuery(null, Labels: ["genre:word", "genre:puzzle"], Controller: "true")));
        Assert.Equal("“genre” isn't a game label here. Use genre:…, style:…, multiplayer:….",
            Validators.MessageOf(validator, new ListCatalogQuery(null, Labels: ["genre"])));
        Assert.Equal("“style:oil” isn't a story label here. Use style:illustrated, style:animated, style:motion-comic.",
            Validators.MessageOf(validator, new ListCatalogQuery(null, Labels: ["style:oil"], Story: new StoryFilter())));
        Assert.Equal("controller must be true or false.", Validators.MessageOf(validator, new ListCatalogQuery(null, Controller: "1")));
    }

    [Fact]
    public async Task More_like_this_needs_the_games_access_and_lists_other_catalog_games_sharing_a_label()
    {
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1)));
        var games = new FakeGames();
        Guid Add(string title, GameAudience audience, params string[] labels)
        {
            var snapshot = new GameSnapshot(Guid.NewGuid(), Workspace, audience, true, true, false);
            games.With(snapshot, title, labels: labels);
            return snapshot.Id;
        }
        var puzzle = Add("Moonstack", GameAudience.Public, "genre:puzzle");
        var alike = Add("Hushlight", GameAudience.Public, "genre:puzzle", "style:3d");
        Add("Rally Court", GameAudience.Public, "genre:sports");
        var hidden = Add("Secret", GameAudience.Private, "genre:puzzle");
        var plain = Add("Plain", GameAudience.Public, "multiplayer:false");
        var likes = new FakeGameLikes();
        likes.Plays[alike] = 7;
        var clock = new FixedClock(Now);
        var handler = new ListSimilarGamesQueryHandler(
            new GameReadService(games, new FakeGrants(), entitlements, new FakeMemberships(), new FakeMakers(), clock),
            new GameCatalogService(games, entitlements, new FakeMakers(), clock), new FakeReadyMedia(), likes, clock, ExampleLabels.Catalog);

        var similar = await handler.Handle(new ListSimilarGamesQuery(null, puzzle), CancellationToken.None);
        var card = Assert.Single(similar.Games!);
        Assert.Equal((alike, 7L), (card.Id, card.Plays));
        Assert.Equal(CatalogSorts.Popular, games.LastOrder!.Sort);
        Assert.Empty((await handler.Handle(new ListSimilarGamesQuery(null, plain), CancellationToken.None)).Games!);
        var unseen = await handler.Handle(new ListSimilarGamesQuery("stranger", hidden), CancellationToken.None);
        Assert.Equal((AccessDecision.NotFound, (IReadOnlyList<GameCardView>?)null), (unseen.Decision, unseen.Games));
    }

    [Fact]
    public async Task A_like_needs_a_signed_in_player_who_may_play_the_game()
    {
        var open = new GameSnapshot(Guid.NewGuid(), Workspace, GameAudience.Public, true, true, false);
        var hidden = new GameSnapshot(Guid.NewGuid(), Workspace, GameAudience.Private, true, true, false);
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1)));
        var likes = new FakeGameLikes();
        var handler = new LikeGameCommandHandler(new GameReadService(new FakeGames().With(open).With(hidden),
            new FakeGrants(), entitlements, new FakeMemberships(), new FakeMakers(), new FixedClock(Now)), likes, new FixedClock(Now));

        Assert.Equal(new LikeGameResult(LikeDecision.SignInRequired),
            await handler.Handle(new LikeGameCommand(null, open.Id, true), CancellationToken.None));
        Assert.Equal(new LikeGameResult(LikeDecision.NotFound),
            await handler.Handle(new LikeGameCommand("ada", hidden.Id, true), CancellationToken.None));
        Assert.Equal(new LikeGameResult(LikeDecision.Done, new GameLikeView(true, 1)),
            await handler.Handle(new LikeGameCommand("ada", open.Id, true), CancellationToken.None));
        Assert.Equal(new LikeGameResult(LikeDecision.Done, new GameLikeView(false, 0)),
            await handler.Handle(new LikeGameCommand("ada", open.Id, false), CancellationToken.None));
        Assert.Empty(likes.Likes);
    }

    [Fact]
    public async Task The_catalog_lists_playable_public_games_with_public_logo_and_cover()
    {
        var game = new GameSnapshot(Guid.NewGuid(), Workspace, GameAudience.Public, true, true, false);
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1)));
        var games = new FakeGames().With(game, "Orbit");
        var media = new FakeReadyMedia();
        media.Ready[game.Id] = [Image(game.Id, GameMediaKind.Logo, 0), Image(game.Id, GameMediaKind.Screenshot, 1),
            Image(game.Id, GameMediaKind.Screenshot, 2)];
        var likes = new FakeGameLikes();
        likes.Plays[game.Id] = 12;
        likes.Likes.Add((game.Id, "fan"));
        var handler = new ListCatalogQueryHandler(new GameCatalogService(games, entitlements, new FakeMakers(), new FixedClock(Now)),
            media, likes, new FixedClock(Now), ExampleLabels.Catalog);

        var card = Assert.Single((await handler.Handle(new ListCatalogQuery(null), CancellationToken.None))!.Items);

        Assert.Equal((game.Id, "Orbit", 12L, 1), (card.Id, card.Title, card.Plays, card.Likes));
        Assert.Null(card.Liked);
        Assert.True(card.Media.Logo!.Public);
        Assert.Equal($"/api/games/{game.Id}/media/{media.Ready[game.Id][1].Id}/w640",
            Assert.Single(card.Media.Gallery).Renditions["w640"].Url);
        Assert.Single((await handler.Handle(new ListCatalogQuery(null, null, "orb"), CancellationToken.None))!.Items);
        Assert.Empty((await handler.Handle(new ListCatalogQuery(null, null, "orbit rocks"), CancellationToken.None))!.Items);
        // A typing mistake shows the closest names, once.
        Assert.Single((await handler.Handle(new ListCatalogQuery(null, null, "orbti"), CancellationToken.None))!.Items);
        var next = new CatalogCursor(0, Now, game.Id).ToString();
        Assert.Empty((await handler.Handle(new ListCatalogQuery(null, next, "orbti"), CancellationToken.None))!.Items);
    }

    [Fact]
    public async Task A_catalog_page_that_takes_too_long_is_unavailable_but_a_caller_who_leaves_just_leaves()
    {
        var games = new FakeGames { BeforeCatalog = ct => Task.Delay(Timeout.Infinite, ct) };
        var media = new FakeReadyMedia();
        var entitlements = new FakeEntitlements();
        var spent = new ListCatalogQueryHandler(new GameCatalogService(games, entitlements, new FakeMakers(), new FixedClock(Now)),
            media, new FakeGameLikes(), new ExpiringClock(Now), ExampleLabels.Catalog);
        Assert.Null(await spent.Handle(new ListCatalogQuery(null), CancellationToken.None));

        var patient = new ListCatalogQueryHandler(new GameCatalogService(games, entitlements, new FakeMakers(), new FixedClock(Now)),
            media, new FakeGameLikes(), new FixedClock(Now), ExampleLabels.Catalog);
        using var gone = new CancellationTokenSource();
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            patient.Handle(new ListCatalogQuery(null), gone.Token));
    }

    [Fact]
    public async Task A_game_card_has_the_reads_access_and_its_images_are_public_only_when_anyone_may_play()
    {
        var shared = new GameSnapshot(Guid.NewGuid(), Workspace, GameAudience.People, true, true, false);
        var open = new GameSnapshot(Guid.NewGuid(), Workspace, GameAudience.Public, true, true, false);
        var draft = new GameSnapshot(Guid.NewGuid(), Workspace, GameAudience.Private, false, true, false);
        var games = new FakeGames().With(shared).With(open).With(draft);
        var memberships = new FakeMemberships().With(Workspace, "editor", WorkspaceRole.Member);
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1)));
        var grants = new FakeGrants { Grant = new PersonPlayGrant(shared.Id, "friend") };
        var media = new FakeReadyMedia();
        media.Ready[shared.Id] = [Image(shared.Id, GameMediaKind.Logo, 0)];
        media.Ready[open.Id] = [Image(open.Id, GameMediaKind.Logo, 0)];
        media.Ready[draft.Id] = [Image(draft.Id, GameMediaKind.Logo, 0)];
        var handler = new GetGameDetailsQueryHandler(
            new GameReadService(games, grants, entitlements, memberships, new FakeMakers(), new FixedClock(Now)), media,
            new FakeGameLikes(), games, new NothingFeatured(), new OperatorOptions(), new FixedClock(Now),
            new AdministrationOptions());
        games.Releases[open.Id] = new GameReleaseNotes("1.2", "Faster.\nFewer bugs.");

        var friend = await handler.Handle(new GetGameDetailsQuery("friend", shared.Id, false), CancellationToken.None);
        Assert.Equal(AccessDecision.Allowed, friend.Decision);
        Assert.False(friend.Game!.Media.Logo!.Public);
        Assert.Equal(AccessDecision.NotFound,
            (await handler.Handle(new GetGameDetailsQuery(null, shared.Id, false), CancellationToken.None)).Decision);

        var anyone = await handler.Handle(new GetGameDetailsQuery(null, open.Id, false), CancellationToken.None);
        Assert.True(anyone.Game!.Media.Logo!.Public);
        Assert.Equal(new GameReleaseNotes("1.2", "Faster.\nFewer bugs."), anyone.Game.Release);
        Assert.Null(friend.Game!.Release);

        var preview = await handler.Handle(new GetGameDetailsQuery("editor", draft.Id, true), CancellationToken.None);
        Assert.False(preview.Game!.Media.Logo!.Public);
        Assert.EndsWith("?preview=true", preview.Game.Media.Logo.Renditions["w640"].Url);
        Assert.Null((await handler.Handle(new GetGameDetailsQuery("editor", draft.Id, false),
            CancellationToken.None)).Game);
    }

    [Fact]
    public async Task The_page_of_a_game_whose_traffic_is_spent_stays_up_and_says_when_play_returns()
    {
        var open = new GameSnapshot(Guid.NewGuid(), Workspace, GameAudience.Public, true, true, false);
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
            Limits: new Dictionary<string, int?> { ["monthly_delivery_mb"] = 0 }));
        var handler = new GetGameDetailsQueryHandler(new GameReadService(new FakeGames().With(open), new FakeGrants(),
            entitlements, new FakeMemberships(), new FakeMakers(), new FixedClock(Now), new NoDownloads()), new FakeReadyMedia(),
            new FakeGameLikes(), new FakeGames(), new NothingFeatured(), new OperatorOptions(), new FixedClock(Now),
            new AdministrationOptions());

        var read = await handler.Handle(new GetGameDetailsQuery(null, open.Id, false), CancellationToken.None);

        Assert.Equal(AccessDecision.Allowed, read.Decision);
        Assert.Equal(new DateTimeOffset(Now.Year, Now.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1),
            read.Game!.PlayReturnsAt);
    }

    private static GameMediaItem Image(Guid gameId, GameMediaKind kind, int position) =>
        new(Guid.NewGuid(), gameId, kind, position, "An image", null, GameMediaStatus.Ready, null, ImageFormat.Png,
            640, 360, Now, [new GameMediaRendition("w640", 640, 360, 1000, new string('a', 64))]);

    private sealed class NothingFeatured : IFeaturedTitles
    {
        public Task<bool> HasAsync(Guid gameId, CancellationToken ct = default) => Task.FromResult(false);
        public Task SetAsync(Guid gameId, bool featured, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeDrafts : IGameDraftStore
    {
        public DraftCreationDecision Answer { get; set; } = DraftCreationDecision.Created;
        public List<(GameDraft, int?)> Created { get; } = [];
        public IReadOnlyList<GameDraft> List { get; } = [];
        public int Lists { get; private set; }
        public List<(TitleFilter, string?, int?, int?)> Pages { get; } = [];

        public Task<DraftCreationResult> CreateWithinLimitAsync(GameDraft draft, int? limit, CreationReceipt? receipt,
        Func<Task<CreationAccess>> recheck,
            CancellationToken cancellationToken = default)
        {
            if (Answer == DraftCreationDecision.Created) Created.Add((draft, limit));
            return Task.FromResult(new DraftCreationResult(Answer, Answer == DraftCreationDecision.Created ? draft : null));
        }

        public Task<IReadOnlyList<GameDraft>> ListAsync(string workspaceId,
            CancellationToken cancellationToken = default)
        {
            Lists++;
            return Task.FromResult<IReadOnlyList<GameDraft>>([.. List]);
        }

        public Task<TitlePage> PageAsync(string workspaceId, TitleFilter filter, string? cursor, int? page, int? limit,
            CancellationToken cancellationToken = default)
        {
            Pages.Add((filter, cursor, page, limit));
            return Task.FromResult(new TitlePage(List, null, List.Count));
        }
    }
}
