using System.Net;
using System.Net.Http.Json;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using Ayrport.Application.Common;
using Ayrport.Application.Gamelets;
using Ayrport.Application.Discussion;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Api;

/// <summary>Public discovery, isolated playback and the editor path all use the same reviewed revision.</summary>
public sealed class StoryExcerptTests
{
    private static Dictionary<string, string?> Settings(string connection, string? root = null) => new()
    {
        ["ConnectionStrings:Database"] = connection,
        ["Storage:Mode"] = "local",
        ["Storage:Root"] = root ?? Path.GetTempPath(),
        ["GameDelivery:Enabled"] = "true",
        ["GameDelivery:RootDomain"] = "games.example.test",
        ["GameDelivery:Scheme"] = "https",
        ["GameDelivery:AppOrigin"] = "https://app.example.test",
        ["Stories:Uploads"] = "true",
        ["Stories:Discovery"] = "true",
        ["Stories:Reading"] = "true",
        ["Stories:Excerpts"] = "true"
    };

    private static Task<TeamPeople> People(string? root = null) => TeamPeople.CreateAsync((connection, subject, claims) =>
        new AyrportApiFactory(Settings(connection, root), configure: b => b.UseTestSubject(subject, claims)));

    private sealed record Story(Guid Id, Guid Release, string Workspace)
    {
        public string Studio => $"/api/workspaces/{Workspace}/stories/{Id}/excerpts";
        public string Url => $"/api/stories/{Id}";
        public string Launch => Url + "/launch";
    }

    private static async Task<Story> SeedAsync(TeamPeople people, AyrportDbContext db, string workspace,
        bool published = true, string sampleRating = "general", string? root = null)
    {
        var story = new Story(Guid.NewGuid(), Guid.NewGuid(), workspace);
        var sample = new ExcerptDeclaration("blue-window", "Blue window", 30, "postcard", sampleRating,
            sampleRating == "general" ? null : "Bereavement");
        var now = DateTimeOffset.UtcNow;
        people.Accounts.Publish(workspace);
        db.Games.Add(new GameRecord
        {
            Id = story.Id, WorkspaceId = workspace, Kind = "story", Slug = $"story-{story.Id:N}",
            Title = "The Lights on Wren Hill", Description = "One last watch", Audience = GameAudience.Public,
            IsPublished = published, ActiveReleaseId = story.Release, CreatedAt = now, UpdatedAt = now,
            Story = new StoryMetadata
            {
                Author = "S. Shore", Language = "en", Minutes = 5
            }
        });
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = story.Release, GameId = story.Id, Sha256 = new string('b', 64),
            StorageKey = $"releases/{story.Release:N}", CreatedAt = now, IsValidated = true, ValidatedAt = now,
            StoryManifestJson = new StoryDeclaration(1, ["logbook", "postcard"], [sample]).Write()
        });
        db.Set<ReleaseGameletRecord>().Add(ReleaseGameletRecord.From(story.Release, sample.AsDeclaration(), 0));
        const string html = "<p>Hello</p>";
        db.ReleaseFiles.Add(new ReleaseFileRecord
        {
            ReleaseId = story.Release, Path = "index.html", Bytes = html.Length, Sha256 = new string('c', 64)
        });
        if (root != null)
        {
            var path = Directory.CreateDirectory(Path.Combine(root, "releases", story.Release.ToString("N")));
            await File.WriteAllTextAsync(Path.Combine(path.FullName, "index.html"), html);
        }
        await db.SaveChangesAsync();
        return story;
    }

    private static async Task<GameletView> Stage(HttpClient editor, Story story)
    {
        using var response = await editor.PostAsJsonAsync(story.Studio, new GameletDraft("excerpt", story.Release, "blue-window"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<GameletView>())!;
    }

    private static Task<HttpResponseMessage> Publish(HttpClient editor, Story story, GameletView card) =>
        editor.PutAsJsonAsync($"{story.Studio}/{card.Id}/publication",
            new { card.StateToken, revisionId = card.Revisions[0].Id });

    [PostgresFact]
    public async Task Retired_excerpt_frees_a_slot_and_its_declared_slug_is_identified_as_reserved()
    {
        await using var people = await People();
        using var owner = people.As("owner");
        await using var db = people.Db();
        var story = await SeedAsync(people, db, await PlayableGames.PersonalAsync(owner));
        var sample = await Stage(owner, story);
        Assert.Null((await owner.GetFromJsonAsync<GameletList>(story.Studio))!.RetiredSlugs);
        var response = await owner.DeleteAsync($"{story.Studio}/{sample.Id}?stateToken={sample.StateToken}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var list = (await owner.GetFromJsonAsync<GameletList>(story.Studio))!;
        Assert.Empty(list.Items);
        Assert.Equal("blue-window", Assert.Single(list.RetiredSlugs!));
        var replace = await owner.PostAsJsonAsync(story.Studio, new GameletDraft("excerpt", story.Release, sample.Slug));
        Assert.Equal(HttpStatusCode.Conflict, replace.StatusCode);
    }

    [PostgresFact]
    public async Task Excerpt_and_reader_share_spoilers_replies_likes_and_publication_controls()
    {
        await using var people = await People();
        using var owner = people.As("owner");
        using var guest = people.Anonymous();
        using var reader = people.As("reader");
        await using var db = people.Db();
        var story = await SeedAsync(people, db, await PlayableGames.PersonalAsync(owner));
        var sample = await Stage(owner, story);
        (await Publish(owner, story, sample)).EnsureSuccessStatusCode();

        var comments = $"/api/games/{story.Id}/comments";
        var message = new { text = "The keeper recognises the signal.", clientRequestId = Guid.NewGuid(), spoiler = true };
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync(comments, message)).StatusCode);
        var response = await reader.PostAsJsonAsync(comments, message);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var root = (await response.Content.ReadFromJsonAsync<CommentView>())!;
        Assert.True(root.Spoiler);
        Assert.Equal(HttpStatusCode.Conflict, (await reader.PostAsJsonAsync(comments,
            message with { spoiler = false })).StatusCode);
        var reply = new { text = "A family signal!", clientRequestId = Guid.NewGuid(), replyToId = root.Id, spoiler = true };
        (await owner.PostAsJsonAsync(comments, reply)).EnsureSuccessStatusCode();
        var thread = await guest.GetFromJsonAsync<CommentPage>($"{comments}/{root.Id}/replies");
        Assert.True(Assert.Single(thread!.Items).Spoiler);
        (await reader.PutAsync($"/api/games/{story.Id}/like", null)).EnsureSuccessStatusCode();
        var visible = Assert.Single((await guest.GetFromJsonAsync<ExploreCard[]>(story.Url + "/excerpts"))!);
        Assert.Equal(2, visible.Counts.Comments);
        Assert.Equal(1, visible.Counts.Likes);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/games/{sample.Id}/comments")).StatusCode);
        (await owner.PutAsJsonAsync(comments + "/settings", new { enabled = false })).EnsureSuccessStatusCode();
        Assert.False((await guest.GetFromJsonAsync<CommentPage>(comments))!.Enabled);
        var disabled = Assert.Single((await guest.GetFromJsonAsync<ExploreCard[]>(story.Url + "/excerpts"))!);
        Assert.False(disabled.DiscussionEnabled);
        Assert.Equal(0, disabled.Counts.Comments);
    }

    [PostgresFact]
    public async Task A_hidden_story_takes_its_excerpts_and_comments_with_it()
    {
        await using var people = await People();
        using var owner = people.As("owner");
        using var guest = people.Anonymous();
        await using var db = people.Db();
        var story = await SeedAsync(people, db, await PlayableGames.PersonalAsync(owner));
        (await Publish(owner, story, await Stage(owner, story))).EnsureSuccessStatusCode();
        var pages = new[] { story.Url, $"/api/games/{story.Id}/comments", story.Url + "/excerpts" };
        var shown = Assert.Single((await guest.GetFromJsonAsync<ExploreCard[]>(pages[2]))!);

        await people.Services.DecideAsync("title", story.Id, hidden: true);
        foreach (var page in pages[..2])
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(page)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync($"{pages[2]}/{shown.GameletId}/launch",
            new { revisionId = shown.RevisionId })).StatusCode);

        await people.Services.DecideAsync("title", story.Id, hidden: false);
        foreach (var page in pages)
            Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(page)).StatusCode);
        Assert.Equal(shown.RevisionId, Assert.Single((await guest.GetFromJsonAsync<ExploreCard[]>(pages[2]))!).RevisionId);
    }

    private sealed record Launch(string EmbedUrl, string ContentOrigin, bool CanSave, string? Entry, Guid? LaunchId)
    {
        internal string Ticket => new Uri(EmbedUrl).Fragment["#ticket=".Length..];
        internal Task<HttpResponseMessage> Redeem(HttpClient client) => client.PostAsJsonAsync(
            ContentOrigin + (Entry == "excerpt" ? "/__gamelet/session" : "/__session"), new { Ticket });
    }

    private static async Task<Launch> Open(HttpClient client, string url, object? body = null)
    {
        using var response = await client.PostAsJsonAsync(url, body ?? new { });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<Launch>())!;
    }

    private static async Task<HttpStatusCode> Document(HttpClient client, Launch launch, HttpResponseMessage session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, launch.ContentOrigin + "/index.html");
        request.Headers.Add("Cookie", Assert.Single(session.Headers.GetValues("Set-Cookie")).Split(';')[0]);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    [PostgresFact]
    public async Task Approved_route_survives_only_while_the_exact_revision_is_visible_and_never_grants_a_win()
    {
        var root = Directory.CreateTempSubdirectory("ayrport-story-");
        try
        {
            await using var people = await People(root.FullName);
            using var owner = people.As("owner");
            using var guest = people.Anonymous();
            using var member = people.As("reader");
            await using var db = people.Db();
            var story = await SeedAsync(people, db, await PlayableGames.PersonalAsync(owner), false, root: root.FullName);
            var card = await Stage(owner, story);
            var revision = Assert.Single(card.Revisions);
            Assert.Equal("excerpt", revision.Entry);
            Assert.True(revision.Available);
            Assert.NotNull(revision.BlockedReason);
            Assert.Equal(card.Id, (await Stage(owner, story)).Id);
            Assert.Equal(HttpStatusCode.Conflict, (await Publish(owner, story, card)).StatusCode);
            var launchPath = $"{story.Url}/excerpts/{card.Id}/launch";
            var body = new { revisionId = revision.Id };
            Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync(launchPath, body)).StatusCode);
            var preview = await Open(owner, launchPath, new { body.revisionId, preview = true });
            Assert.False(preview.CanSave);
            Assert.Equal("excerpt", preview.Entry);
            Assert.False((await Open(owner, story.Launch + $"?preview=true&release={story.Release}")).CanSave);
            var review = story.Launch + $"?preview=true&release={story.Release}&excerpt={card.Id}&revision={revision.Id}";
            Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsync(review, null)).StatusCode);
            var draftReader = await Open(owner, review);
            Assert.False(draftReader.CanSave);
            using var previewSession = await draftReader.Redeem(guest);
            Assert.Equal("1", Assert.Single(previewSession.Headers.GetValues("X-Ayrport-Story")));
            Assert.Equal("blue-window", Assert.Single(previewSession.Headers.GetValues("X-Ayrport-Continue")));
            await db.Games.Where(g => g.Id == story.Id).ExecuteUpdateAsync(q => q.SetProperty(g => g.IsPublished, true));
            var saves = $"/api/games/{story.Id}/saves";
            Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync(saves)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(saves + "?preview=true")).StatusCode);
            var live = (await (await Publish(owner, story, card)).Content.ReadFromJsonAsync<GameletView>())!;
            Assert.Equal(revision.Id, live.ActiveRevisionId);
            var listed = Assert.Single((await guest.GetFromJsonAsync<ExploreCard[]>(story.Url + "/excerpts"))!);
            Assert.Equal("story", listed.Kind);
            Assert.Equal("excerpt", listed.Entry);
            Assert.Null(listed.AchievementId);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/games/{story.Id}/gamelets")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsync($"/api/games/{story.Id}/launch", null)).StatusCode);

            var sample = await Open(member, launchPath, body);
            Assert.False(sample.CanSave);
            using var session = await sample.Redeem(guest);
            Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);
            Assert.Equal("blue-window", Assert.Single(session.Headers.GetValues("X-Ayrport-Excerpt")));
            Assert.False(session.Headers.Contains("X-Ayrport-Gamelet"));
            Assert.Equal(HttpStatusCode.OK, await Document(guest, sample, session));
            Assert.Equal(HttpStatusCode.NotFound, (await member.PostAsJsonAsync(
                $"/api/games/{story.Id}/gamelets/{card.Id}/launches/{sample.LaunchId}/complete",
                new { outcome = "won" })).StatusCode);
            Assert.False(await db.GameletCompletions.AnyAsync());
            var continuation = story.Launch + $"?excerpt={card.Id}&revision={revision.Id}";
            Assert.Equal(HttpStatusCode.BadRequest, (await guest.PostAsync(continuation + "&target=arbitrary", null)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await guest.PostAsJsonAsync(continuation, new { choices = "state" })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsync(
                story.Launch + $"?excerpt={Guid.NewGuid()}&revision={revision.Id}", null)).StatusCode);
            var reader = await Open(guest, continuation);
            using var boot = await guest.GetAsync(reader.EmbedUrl);
            Assert.Contains("Opening your story…", await boot.Content.ReadAsStringAsync());
            using var reading = await reader.Redeem(guest);
            Assert.Equal(HttpStatusCode.NoContent, reading.StatusCode);
            Assert.Equal("blue-window", Assert.Single(reading.Headers.GetValues("X-Ayrport-Continue")));
            var pending = await Open(guest, continuation);
            var withdrawn = await owner.PutAsJsonAsync($"{story.Studio}/{card.Id}/publication",
                new { live.StateToken, revisionId = (Guid?)null });
            Assert.True(withdrawn.IsSuccessStatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await pending.Redeem(guest)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, await Document(guest, sample, session));
            Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsync(continuation, null)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await guest.PostAsync(story.Launch, null)).StatusCode);
        }
        finally { root.Delete(recursive: true); }
    }

    [PostgresFact]
    public async Task Kinds_take_turns_across_pages_until_one_runs_out()
    {
        await using var people = await People();
        using var owner = people.As("owner");
        using var guest = people.Anonymous();
        await using var db = people.Db();
        var workspace = await PlayableGames.PersonalAsync(owner);
        for (var n = 0; n < 3; n++)
        {
            var story = await SeedAsync(people, db, workspace);
            (await Publish(owner, story, await Stage(owner, story))).EnsureSuccessStatusCode();
        }
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var release = (await db.Games.SingleAsync(g => g.Id == game)).ActiveReleaseId!.Value;
        var store = new GameletStudioStore(db);
        for (var n = 1; n <= 17; n++)
        {
            var slug = $"challenge-{n}";
            db.Set<ReleaseGameletRecord>().Add(ReleaseGameletRecord.From(release, new(slug, "Sun", "Go", 10, null), n));
            await db.SaveChangesAsync();
            var draft = await store.SaveAsync(new("owner", workspace, game, GameletChange.Create,
                Draft: new("project", release, slug)), DateTimeOffset.UtcNow, default);
            var item = draft.Item!;
            var live = await store.SaveAsync(new("owner", workspace, game, GameletChange.Publish, item.Id,
                StateToken: item.StateToken, RevisionId: item.Revisions[0].Id), DateTimeOffset.UtcNow, default);
            Assert.Equal(GameletResult.Ok, live.Result);
        }
        var results = new List<ExploreCard>();
        string? cursor = null;
        do
        {
            var page = (await guest.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?limit=4" +
                (cursor == null ? "" : "&cursor=" + cursor)))!;
            results.AddRange(page.Items);
            Assert.True(results.Count <= 20);
            cursor = page.NextCursor;
        } while (cursor != null);
        Assert.Equal(20, results.Select(c => c.GameletId).Distinct().Count());
        // One of each while there are stories, whichever is first, and games after that.
        foreach (var turn in results.Take(6).Chunk(2)) Assert.Equal(["game", "story"], turn.Select(c => c.Kind).Order());
        Assert.All(results.Skip(6), card => Assert.Equal("game", card.Kind));
        Assert.Equal(3, (await guest.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?kinds=story"))!.Items.Count);
        Assert.Equal(17, (await guest.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?kinds=game&limit=20"))!.Items.Count);
    }

    [PostgresFact]
    public async Task Workspace_scope_advisories_release_pins_and_server_switches_are_enforced_on_each_route()
    {
        await using var people = await People();
        using var owner = people.As("owner");
        using var guest = people.Anonymous();
        await using var db = people.Db();
        var workspace = people.Accounts.Team("story-team", "owner");
        var story = await SeedAsync(people, db, workspace);
        var mature = await SeedAsync(people, db, workspace, sampleRating: "mature");
        var draft = await Stage(owner, mature);
        Assert.Contains("mature themes", draft.Revisions[0].BlockedReason!);
        Assert.Equal(HttpStatusCode.Conflict, (await Publish(owner, mature, draft)).StatusCode);
        // A story that says so itself asks its readers first, so its scenes may have them too.
        await db.Games.Where(g => g.Id == mature.Id).ExecuteUpdateAsync(set => set
            .SetProperty(g => g.LiveSuitability, ContentRating.Mature).SetProperty(g => g.LiveContentNotes, "Bereavement"));
        (await Publish(owner, mature, draft)).EnsureSuccessStatusCode();
        Assert.Empty((await guest.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore"))!.Items);
        var asks = Assert.Single((await guest.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?includeMature=true"))!.Items);
        Assert.Equal((mature.Id, true, "Bereavement", ""), (asks.GameId, asks.RequiresAcknowledgement, asks.ContentNotes, asks.Objective));
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        using var writer = host.ClientFor(await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write));
        using var publisher = host.ClientFor(await TestKeys.MakeAsync(owner, workspace, AgentScopes.All));
        var card = await Stage(writer, story);
        var paths = $"{story.Url}/excerpts/{card.Id}/launch";
        var revisionId = card.Revisions[0].Id;
        Assert.Equal(HttpStatusCode.Forbidden, (await Publish(writer, story, card)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await writer.PostAsync(story.Launch, null)).StatusCode);
        var personal = await SeedAsync(people, db, await PlayableGames.PersonalAsync(owner));
        Assert.Equal(HttpStatusCode.NotFound, (await writer.PostAsync(personal.Launch + "?preview=true", null)).StatusCode);
        Assert.False((await Open(writer, story.Launch + "?preview=true")).CanSave);
        Assert.False((await Open(writer, paths, new { revisionId, preview = true })).CanSave);
        Assert.Equal(HttpStatusCode.Forbidden, (await publisher.PostAsJsonAsync(paths, new { revisionId })).StatusCode);
        var live = (await (await Publish(publisher, story, card)).Content.ReadFromJsonAsync<GameletView>())!;
        Assert.Equal(revisionId, live.ActiveRevisionId);
        Assert.Single((await guest.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?kinds=story"))!.Items);
        var disabled = Settings(people.ConnectionString);
        disabled["Stories:Excerpts"] = "false";
        await using var other = new AyrportApiFactory(disabled) { Accounts = people.Accounts };
        using var limited = other.CreateClient();
        Assert.Empty((await limited.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?kinds=story"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await limited.PostAsJsonAsync(paths, new { revisionId })).StatusCode);

        // An identical manifest on a fresh release still requires fresh approval.
        var original = await db.GameReleases.AsNoTracking().SingleAsync(r => r.Id == story.Release);
        original.Id = Guid.NewGuid();
        original.StorageKey = $"releases/{original.Id:N}";
        original.Sha256 = new string('d', 64);
        db.GameReleases.Add(original);
        var declaration = StoryDeclaration.Read(original.StoryManifestJson)!.Excerpts[0].AsDeclaration();
        db.Set<ReleaseGameletRecord>().Add(ReleaseGameletRecord.From(original.Id, declaration, 0));
        await db.SaveChangesAsync();
        await db.Games.Where(g => g.Id == story.Id).ExecuteUpdateAsync(set => set.SetProperty(g => g.ActiveReleaseId, original.Id));
        Assert.Empty((await guest.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?kinds=story"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync(paths, new { revisionId })).StatusCode);
        var stale = (await owner.GetFromJsonAsync<GameletList>(story.Studio))!.Items.Single();
        Assert.False(stale.Revisions.Single().Available);
        Assert.Equal(HttpStatusCode.Conflict, (await Publish(publisher, story, stale)).StatusCode);
        using var revision = await writer.PostAsJsonAsync($"{story.Studio}/{card.Id}/revisions",
            new GameletDraft("excerpt", original.Id, StateToken: live.StateToken));
        var updated = (await revision.Content.ReadFromJsonAsync<GameletView>())!;
        Assert.Equal(2, updated.Revisions.Count);
        Assert.True(updated.Revisions[0].Available);
        (await Publish(publisher, story, updated)).EnsureSuccessStatusCode();
        db.ChangeTracker.Clear(); // The release switch used ExecuteUpdate without tracking.
        var parent = await db.Games.SingleAsync(g => g.Id == story.Id);
        (parent.LiveSuitability, parent.LiveContentNotes) = (ContentRating.Mature, "Storm at sea");
        await db.SaveChangesAsync();
        Assert.Empty((await guest.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?kinds=story"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsync(story.Launch, null)).StatusCode);
        using var acceptance = await guest.PostAsJsonAsync($"/api/games/{story.Id}/acknowledge", new { contentNotes = "Storm at sea" });
        Assert.Equal(HttpStatusCode.NoContent, acceptance.StatusCode);
        guest.DefaultRequestHeaders.Add("Cookie", Assert.Single(acceptance.Headers.GetValues("Set-Cookie")).Split(';')[0]);
        using var sandbox = people.Anonymous();
        var approved = await Open(guest, story.Launch);
        Assert.Equal(HttpStatusCode.NoContent, (await approved.Redeem(sandbox)).StatusCode);
        var excerpt = await Open(guest, paths, new { revisionId = updated.Revisions[0].Id });
        Assert.Equal(HttpStatusCode.NoContent, (await excerpt.Redeem(sandbox)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await sandbox.PostAsJsonAsync(paths,
            new { revisionId = updated.Revisions[0].Id })).StatusCode);
        var changed = await Open(guest, story.Launch);
        parent.LiveContentNotes = "New advisory";
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await changed.Redeem(sandbox)).StatusCode);
    }
}
