using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Tests.Application;

/// <summary>Drafts in the studio, a work's card and the catalog (D5): the handlers' rules and the validators' answers.</summary>
public sealed class WorkHandlersTests
{
    private const string Workspace = "ws_studio";
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private const string InvalidWork = "Check the title, slug and description.";
    private readonly FakeWorkspaceDirectory directory = new FakeWorkspaceDirectory().With(Workspace, "Moonlit Studio");

    private static CreateWorkCommand Create(string workspace = Workspace, string slug = "orbit", string title = "Orbit",
        string description = "") => new("editor", workspace, slug, title, description);

    [Fact]
    public void A_draft_needs_a_workspace_a_slug_a_title_and_a_short_description()
    {
        var validator = new CreateWorkCommandValidator();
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
            Assert.Equal(InvalidWork, Validators.MessageOf(validator, invalid));
    }

    [Fact]
    public async Task A_draft_is_private_trimmed_and_counted_against_the_works_limit()
    {
        var drafts = new FakeDrafts();
        var memberships = new FakeMemberships().With(Workspace, "editor", WorkspaceRole.Member);
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
            Limits: new Dictionary<string, int?> { ["games"] = 7 }));
        var handler = new CreateWorkCommandHandler(drafts, entitlements, memberships, new FixedClock(Now), ExampleLabels.Catalog);

        var result = await handler.Handle(Create(title: "  Orbit  ", description: "  Fly.  ") with
        {
            Labels = ["multiplayer:false", "genre:arcade"]
        }, CancellationToken.None);

        Assert.Equal(DraftCreationDecision.Created, result.Decision);
        var (draft, limit) = Assert.Single(drafts.Created);
        Assert.Equal(7, limit);
        Assert.Same(draft, result.Work);
        Assert.Equal(new NewWork(draft.Id, Workspace, "orbit", "Orbit", "Fly.", WorkAudience.Private, Now),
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
        var handler = new CreateWorkCommandHandler(new FakeDrafts { Answer = decision },
            new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1))),
            new FakeMemberships().With(Workspace, "editor", WorkspaceRole.Owner), new FixedClock(Now), ExampleLabels.Catalog);

        var result = await handler.Handle(Create(), CancellationToken.None);

        Assert.Equal(decision, result.Decision);
        Assert.Null(result.Work);
    }

    [Fact]
    public async Task Only_a_publishing_editor_creates_drafts()
    {
        var drafts = new FakeDrafts();
        var memberships = new FakeMemberships().With(Workspace, "viewer", WorkspaceRole.Viewer)
            .With(Workspace, "editor", WorkspaceRole.Admin);
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now));
        var handler = new CreateWorkCommandHandler(drafts, entitlements, memberships, new FixedClock(Now), ExampleLabels.Catalog);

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
    public async Task The_studio_work_list_is_for_editors_only()
    {
        var drafts = new FakeDrafts();
        var memberships = new FakeMemberships().With(Workspace, "viewer", WorkspaceRole.Viewer)
            .With(Workspace, "editor", WorkspaceRole.Member);
        var handler = new ListWorkspaceWorksQueryHandler(drafts, memberships);
        var pages = new PageWorkspaceWorksQueryHandler(drafts, memberships);

        Assert.Equal(drafts.List, await handler.Handle(new ListWorkspaceWorksQuery("editor", Workspace),
            CancellationToken.None));
        Assert.Null(await handler.Handle(new ListWorkspaceWorksQuery("viewer", Workspace), CancellationToken.None));
        Assert.Null(await handler.Handle(new ListWorkspaceWorksQuery("stranger", Workspace), CancellationToken.None));
        Assert.Null(await handler.Handle(new ListWorkspaceWorksQuery(null, Workspace), CancellationToken.None));
        Assert.Equal(1, drafts.Lists);

        var asked = new PageWorkspaceWorksQuery("editor", Workspace, " Sea  shore ", "Offline", "Team", "after", 3, 20);
        Assert.NotNull(await pages.Handle(asked, CancellationToken.None));
        var (filter, cursor, page, limit) = Assert.Single(drafts.Pages);
        Assert.Equal(["Sea", "shore"], filter.Words);
        Assert.Equal((TitleState.Offline, WorkAudience.Team, "after", 3, 20),
            (filter.State, filter.Audience, cursor, page, limit));
        foreach (var subject in new[] { "viewer", "stranger", null })
            Assert.Null(await pages.Handle(asked with { Subject = subject }, CancellationToken.None));
        Assert.Single(drafts.Pages);
    }

    [Fact]
    public void The_studio_work_list_refuses_a_filter_it_does_not_know()
    {
        var validator = new PageWorkspaceWorksQueryValidator();
        var all = new PageWorkspaceWorksQuery("editor", Workspace);
        Assert.Null(Validators.MessageOf(validator, all));
        Assert.Null(Validators.MessageOf(validator, all with { Query = new string('a', 100), State = "Draft", Audience = "Private" }));
        Assert.Equal("Search for at most 100 characters.", Validators.MessageOf(validator, all with { Query = new string('a', 101) }));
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
        Assert.Equal("“genre” isn't a label here. Use genre:…, style:…, multiplayer:….",
            Validators.MessageOf(validator, new ListCatalogQuery(null, Labels: ["genre"])));
        Assert.Null(Validators.MessageOf(validator, new ListCatalogQuery(null, Category: "interactive-story")));
        Assert.Equal("Choose one category using lowercase letters, digits and hyphens.",
            Validators.MessageOf(validator, new ListCatalogQuery(null, Category: "story,music")));
        Assert.Equal("controller must be true or false.", Validators.MessageOf(validator, new ListCatalogQuery(null, Controller: "1")));
    }

    [Fact]
    public async Task More_like_this_needs_the_works_access_and_lists_other_catalog_works_sharing_a_label()
    {
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1)));
        var works = new FakeWorks();
        Guid Add(string title, WorkAudience audience, params string[] labels)
        {
            var snapshot = new WorkSnapshot(Guid.NewGuid(), Workspace, audience, true, true, false);
            works.With(snapshot, title, labels: labels);
            return snapshot.Id;
        }
        var puzzle = Add("Moonstack", WorkAudience.Public, "genre:puzzle");
        var alike = Add("Hushlight", WorkAudience.Public, "genre:puzzle", "style:3d");
        Add("Rally Court", WorkAudience.Public, "genre:sports");
        var hidden = Add("Secret", WorkAudience.Private, "genre:puzzle");
        var plain = Add("Plain", WorkAudience.Public, "multiplayer:false");
        var likes = new FakeWorkLikes();
        likes.Plays[alike] = 7;
        var clock = new FixedClock(Now);
        var handler = new ListSimilarWorksQueryHandler(
            new WorkReadService(works, new FakeGrants(), entitlements, new FakeMemberships(), new FakeMakers(), clock),
            new CatalogService(works, entitlements, new FakeMakers(), clock), new FakeReadyMedia(), likes, clock, ExampleLabels.Catalog);

        var similar = await handler.Handle(new ListSimilarWorksQuery(null, puzzle), CancellationToken.None);
        var card = Assert.Single(similar.Works!);
        Assert.Equal((alike, 7L), (card.Id, card.Plays));
        Assert.Equal(CatalogSorts.Popular, works.LastOrder!.Sort);
        Assert.Empty((await handler.Handle(new ListSimilarWorksQuery(null, plain), CancellationToken.None)).Works!);
        var unseen = await handler.Handle(new ListSimilarWorksQuery("stranger", hidden), CancellationToken.None);
        Assert.Equal((AccessDecision.NotFound, (IReadOnlyList<WorkView>?)null), (unseen.Decision, unseen.Works));
    }

    [Fact]
    public async Task A_like_needs_a_signed_in_player_who_may_play_the_work()
    {
        var open = new WorkSnapshot(Guid.NewGuid(), Workspace, WorkAudience.Public, true, true, false);
        var hidden = new WorkSnapshot(Guid.NewGuid(), Workspace, WorkAudience.Private, true, true, false);
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1)));
        var likes = new FakeWorkLikes();
        var handler = new LikeWorkCommandHandler(new WorkReadService(new FakeWorks().With(open).With(hidden),
            new FakeGrants(), entitlements, new FakeMemberships(), new FakeMakers(), new FixedClock(Now)), likes, new FixedClock(Now));

        Assert.Equal(new LikeWorkResult(LikeDecision.SignInRequired),
            await handler.Handle(new LikeWorkCommand(null, open.Id, true), CancellationToken.None));
        Assert.Equal(new LikeWorkResult(LikeDecision.NotFound),
            await handler.Handle(new LikeWorkCommand("ada", hidden.Id, true), CancellationToken.None));
        Assert.Equal(new LikeWorkResult(LikeDecision.Done, new WorkLikeView(true, 1)),
            await handler.Handle(new LikeWorkCommand("ada", open.Id, true), CancellationToken.None));
        Assert.Equal(new LikeWorkResult(LikeDecision.Done, new WorkLikeView(false, 0)),
            await handler.Handle(new LikeWorkCommand("ada", open.Id, false), CancellationToken.None));
        Assert.Empty(likes.Likes);
    }

    [Fact]
    public async Task The_catalog_lists_playable_public_works_with_public_logo_and_cover()
    {
        var work = new WorkSnapshot(Guid.NewGuid(), Workspace, WorkAudience.Public, true, true, false);
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1)));
        var works = new FakeWorks().With(work, "Orbit");
        var media = new FakeReadyMedia();
        media.Ready[work.Id] = [Image(work.Id, WorkMediaKind.Logo, 0), Image(work.Id, WorkMediaKind.Screenshot, 1),
            Image(work.Id, WorkMediaKind.Screenshot, 2)];
        var likes = new FakeWorkLikes();
        likes.Plays[work.Id] = 12;
        likes.Likes.Add((work.Id, "fan"));
        var handler = new ListCatalogQueryHandler(new CatalogService(works, entitlements, new FakeMakers(), new FixedClock(Now)),
            media, likes, new FixedClock(Now), ExampleLabels.Catalog);

        var card = Assert.Single((await handler.Handle(new ListCatalogQuery(null), CancellationToken.None))!.Items);

        Assert.Equal((work.Id, "Orbit", 12L, 1), (card.Id, card.Title, card.Plays, card.Likes));
        Assert.Null(card.Liked);
        Assert.True(card.Media.Logo!.Public);
        Assert.Equal($"/api/works/{work.Id}/media/{media.Ready[work.Id][1].Id}/w640",
            Assert.Single(card.Media.Gallery).Renditions["w640"].Url);
        Assert.Single((await handler.Handle(new ListCatalogQuery(null, null, "orb"), CancellationToken.None))!.Items);
        Assert.Empty((await handler.Handle(new ListCatalogQuery(null, null, "orbit rocks"), CancellationToken.None))!.Items);
        // A typing mistake shows the closest names, once.
        Assert.Single((await handler.Handle(new ListCatalogQuery(null, null, "orbti"), CancellationToken.None))!.Items);
        var next = new CatalogCursor(0, Now, work.Id).ToString();
        Assert.Empty((await handler.Handle(new ListCatalogQuery(null, next, "orbti"), CancellationToken.None))!.Items);
    }

    [Fact]
    public async Task A_catalog_page_that_takes_too_long_is_unavailable_but_a_caller_who_leaves_just_leaves()
    {
        var works = new FakeWorks { BeforeCatalog = ct => Task.Delay(Timeout.Infinite, ct) };
        var media = new FakeReadyMedia();
        var entitlements = new FakeEntitlements();
        var spent = new ListCatalogQueryHandler(new CatalogService(works, entitlements, new FakeMakers(), new FixedClock(Now)),
            media, new FakeWorkLikes(), new ExpiringClock(Now), ExampleLabels.Catalog);
        Assert.Null(await spent.Handle(new ListCatalogQuery(null), CancellationToken.None));

        var patient = new ListCatalogQueryHandler(new CatalogService(works, entitlements, new FakeMakers(), new FixedClock(Now)),
            media, new FakeWorkLikes(), new FixedClock(Now), ExampleLabels.Catalog);
        using var gone = new CancellationTokenSource();
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            patient.Handle(new ListCatalogQuery(null), gone.Token));
    }

    [Fact]
    public async Task A_work_card_has_the_reads_access_and_its_images_are_public_only_when_anyone_may_play()
    {
        var shared = new WorkSnapshot(Guid.NewGuid(), Workspace, WorkAudience.People, true, true, false);
        var open = new WorkSnapshot(Guid.NewGuid(), Workspace, WorkAudience.Public, true, true, false);
        var draft = new WorkSnapshot(Guid.NewGuid(), Workspace, WorkAudience.Private, false, true, false);
        var works = new FakeWorks().With(shared).With(open).With(draft);
        var memberships = new FakeMemberships().With(Workspace, "editor", WorkspaceRole.Member);
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1)));
        var grants = new FakeGrants { Grant = new PersonPlayGrant(shared.Id, "friend") };
        var media = new FakeReadyMedia();
        media.Ready[shared.Id] = [Image(shared.Id, WorkMediaKind.Logo, 0)];
        media.Ready[open.Id] = [Image(open.Id, WorkMediaKind.Logo, 0)];
        media.Ready[draft.Id] = [Image(draft.Id, WorkMediaKind.Logo, 0)];
        var handler = new GetWorkDetailsQueryHandler(
            new WorkReadService(works, grants, entitlements, memberships, new FakeMakers(), new FixedClock(Now)), media,
            new FakeWorkLikes(), works, new NothingFeatured(), new OperatorOptions(), new FixedClock(Now),
            new AdministrationOptions());
        works.Releases[open.Id] = new WorkReleaseNotes("1.2", "Faster.\nFewer bugs.");

        var friend = await handler.Handle(new GetWorkDetailsQuery("friend", shared.Id, false), CancellationToken.None);
        Assert.Equal(AccessDecision.Allowed, friend.Decision);
        Assert.False(friend.Work!.Media.Logo!.Public);
        Assert.Equal(AccessDecision.NotFound,
            (await handler.Handle(new GetWorkDetailsQuery(null, shared.Id, false), CancellationToken.None)).Decision);

        var anyone = await handler.Handle(new GetWorkDetailsQuery(null, open.Id, false), CancellationToken.None);
        Assert.True(anyone.Work!.Media.Logo!.Public);
        Assert.Equal(new WorkReleaseNotes("1.2", "Faster.\nFewer bugs."), anyone.Work.Release);
        Assert.Null(friend.Work!.Release);

        var preview = await handler.Handle(new GetWorkDetailsQuery("editor", draft.Id, true), CancellationToken.None);
        Assert.False(preview.Work!.Media.Logo!.Public);
        Assert.EndsWith("?preview=true", preview.Work.Media.Logo.Renditions["w640"].Url);
        Assert.Null((await handler.Handle(new GetWorkDetailsQuery("editor", draft.Id, false),
            CancellationToken.None)).Work);
    }

    [Fact]
    public async Task The_page_of_a_work_whose_traffic_is_spent_stays_up_and_says_when_play_returns()
    {
        var open = new WorkSnapshot(Guid.NewGuid(), Workspace, WorkAudience.Public, true, true, false);
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement(Workspace, true, Now.AddDays(1),
            Limits: new Dictionary<string, int?> { ["monthly_delivery_mb"] = 0 }));
        var handler = new GetWorkDetailsQueryHandler(new WorkReadService(new FakeWorks().With(open), new FakeGrants(),
            entitlements, new FakeMemberships(), new FakeMakers(), new FixedClock(Now), new NoDownloads()), new FakeReadyMedia(),
            new FakeWorkLikes(), new FakeWorks(), new NothingFeatured(), new OperatorOptions(), new FixedClock(Now),
            new AdministrationOptions());

        var read = await handler.Handle(new GetWorkDetailsQuery(null, open.Id, false), CancellationToken.None);

        Assert.Equal(AccessDecision.Allowed, read.Decision);
        Assert.Equal(new DateTimeOffset(Now.Year, Now.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1),
            read.Work!.PlayReturnsAt);
    }

    private static WorkMediaItem Image(Guid workId, WorkMediaKind kind, int position) =>
        new(Guid.NewGuid(), workId, kind, position, "An image", null, WorkMediaStatus.Ready, null, ImageFormat.Png,
            640, 360, Now, [new WorkMediaRendition("w640", 640, 360, 1000, new string('a', 64))]);

    private sealed class NothingFeatured : IFeaturedTitles
    {
        public Task<bool> HasAsync(Guid workId, CancellationToken ct = default) => Task.FromResult(false);
        public Task SetAsync(Guid workId, bool featured, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeDrafts : INewWorkStore
    {
        public DraftCreationDecision Answer { get; set; } = DraftCreationDecision.Created;
        public List<(NewWork, int?)> Created { get; } = [];
        public IReadOnlyList<NewWork> List { get; } = [];
        public int Lists { get; private set; }
        public List<(TitleFilter, string?, int?, int?)> Pages { get; } = [];

        public Task<DraftCreationResult> CreateWithinLimitAsync(NewWork draft, int? limit, CreationReceipt? receipt,
        Func<Task<CreationAccess>> recheck,
            CancellationToken cancellationToken = default)
        {
            if (Answer == DraftCreationDecision.Created) Created.Add((draft, limit));
            return Task.FromResult(new DraftCreationResult(Answer, Answer == DraftCreationDecision.Created ? draft : null));
        }

        public Task<IReadOnlyList<NewWork>> ListAsync(string workspaceId,
            CancellationToken cancellationToken = default)
        {
            Lists++;
            return Task.FromResult<IReadOnlyList<NewWork>>([.. List]);
        }

        public Task<TitlePage> PageAsync(string workspaceId, TitleFilter filter, string? cursor, int? page, int? limit,
            CancellationToken cancellationToken = default)
        {
            Pages.Add((filter, cursor, page, limit));
            return Task.FromResult(new TitlePage(List, null, List.Count));
        }
    }
}
