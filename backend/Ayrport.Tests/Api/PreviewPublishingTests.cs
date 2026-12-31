using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Common;
using Ayrport.Application.Previews;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Ayrport.Tests.Api;

public sealed class PreviewPublishingTests
{
    private static async Task<Guid> Declare(AyrportDbContext db, Guid work, params string[] slugs)
    {
        var release = (await db.Works.SingleAsync(g => g.Id == work)).ActiveReleaseId!.Value;
        var profile = new ArtifactProfile("play", ["game"], [], [],
            [.. slugs.Select(slug => new ArtifactPreview(slug, "challenge", "First light", 15, "Tap the sun"))]);
        PreviewFixtures.AddPreviews(db, await db.WorkReleases.SingleAsync(r => r.Id == release), profile);
        await db.SaveChangesAsync();
        return release;
    }

    private static async Task<PreviewView> Item(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.True(response.StatusCode == expected, await response.Content.ReadAsStringAsync());
        var item = await response.Content.ReadFromJsonAsync<PreviewView>();
        Assert.NotNull(item);
        return item;
    }

    private static Task<PreviewView> Create(HttpClient editor, string path, Guid release, string slug) =>
        Stage(editor, path, new("project", release, slug));

    private static async Task<PreviewView> Stage(HttpClient editor, string path, PreviewDraft body) =>
        await Item(await editor.PostAsJsonAsync(path, body), HttpStatusCode.Created);

    private static Task<HttpResponseMessage> Publish(HttpClient editor, string path, PreviewView item,
        Guid? revisionId) => editor.PutAsJsonAsync($"{path}/{item.Id}/publication", new { item.StateToken, revisionId });

    [PostgresFact]
    public async Task Revisions_require_active_declarations_and_go_offline_on_incompatible_release_changes()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var owner = people.As("owner");
        using var visitor = people.Anonymous();
        var workspace = people.Accounts.Team("preview-team", "owner");
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
        var path = $"/api/workspaces/{workspace}/works/{work}/previews";
        var publicPath = $"/api/works/{work}/previews";
        var release = await Declare(db, work, "day-one");
        var body = new PreviewDraft("project", release, "day-one");
        var list = (await owner.GetFromJsonAsync<PreviewList>(path))!;
        Assert.Equal(release, list.ReleaseId);
        Assert.Equal("day-one", Assert.Single(list.Declarations).Slug);
        var bytes = await RetainedStorage.UsedBytesAsync(db, workspace, default);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(path,
            new { entry = "project", slug = "day-one", releaseId = release, html = "unsafe" })).StatusCode);
        await TeamPeople.AssertProblemAsync(await owner.PostAsJsonAsync(path, body with { Entry = "html" }),
            HttpStatusCode.BadRequest, "invalid-request");
        await TeamPeople.AssertProblemAsync(await owner.PostAsJsonAsync(path, body with { Slug = "missing" }),
            HttpStatusCode.BadRequest, "invalid-request");
        await TeamPeople.AssertProblemAsync(await owner.PostAsJsonAsync(path, body with { ReleaseId = Guid.NewGuid() }),
            HttpStatusCode.Conflict, "preview-conflict");
        var draft = await Stage(owner, path, body);
        Assert.Null(draft.ActiveRevisionId);
        var revision = Assert.Single(draft.Revisions);
        Assert.Equal("project", revision.Entry);
        Assert.True(revision.Available);
        Assert.Equal("First light", revision.Title);
        Assert.Equal(64, revision.Sha256.Length);
        Assert.Equal(draft.Id, (await Stage(owner, path, body)).Id);
        Assert.Equal(bytes, await RetainedStorage.UsedBytesAsync(db, workspace, default));
        Assert.Empty((await visitor.GetFromJsonAsync<ExploreCard[]>(publicPath))!);
        var published = await Item(await Publish(owner, path, draft, revision.Id), HttpStatusCode.OK);
        Assert.Equal(revision.Id, published.ActiveRevisionId);
        Assert.Equal(revision.Id, Assert.Single((await visitor.GetFromJsonAsync<ExploreCard[]>(publicPath))!).RevisionId);
        var next = Guid.NewGuid();
        var replacement = new WorkReleaseRecord
        {
            Id = next, WorkId = work, Sha256 = new string('d', 64), StorageKey = "releases/" + next.ToString("N"),
            IsValidated = true, CreatedAt = DateTimeOffset.UtcNow, ValidatedAt = DateTimeOffset.UtcNow
        };
        db.WorkReleases.Add(replacement);
        db.ReleaseFiles.Add(new ReleaseFileRecord { ReleaseId = next, Path = "index.html", Bytes = 10, Sha256 = new string('b', 64) });
        PreviewFixtures.AddPreviews(db, replacement, new("play", ["game"], [], [],
            [new("day-one", "challenge", "New sun", 20, "Find the sun")]));
        await db.SaveChangesAsync();
        await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(q => q.SetProperty(g => g.ActiveReleaseId, next));
        Assert.Empty((await visitor.GetFromJsonAsync<ExploreCard[]>(publicPath))!);
        Assert.False((await owner.GetFromJsonAsync<PreviewList>(path))!.Items[0].Revisions[0].Available);
        await TeamPeople.AssertProblemAsync(await Publish(owner, path, published, revision.Id),
            HttpStatusCode.Conflict, "preview-conflict");
        var updated = await Stage(owner, $"{path}/{draft.Id}/revisions",
            new("project", next, StateToken: published.StateToken));
        Assert.Equal(2, updated.Revisions.Count);
        Assert.Equal(draft.Id, updated.Id);
        Assert.Equal("New sun", updated.Revisions[0].Title);
        await TeamPeople.AssertProblemAsync(await Publish(owner, path, published, null),
            HttpStatusCode.Conflict, "preview-conflict");
        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.DeleteAsync($"{path}/{draft.Id}?stateToken={updated.StateToken}")).StatusCode);
        Assert.Empty((await visitor.GetFromJsonAsync<ExploreCard[]>(publicPath))!);
        // Retiring a preview does not discard either version's release files or bill them twice.
        var replacementBytes = await db.ReleaseFiles.Where(f => f.ReleaseId == next).SumAsync(f => f.Bytes);
        Assert.Equal(bytes + replacementBytes, await RetainedStorage.UsedBytesAsync(db, workspace, default));
    }

    [PostgresFact]
    public async Task Artifact_previews_require_a_new_review_even_for_a_repeat_upload()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var owner = people.As("owner");
        using var visitor = people.Anonymous();
        var workspace = people.Accounts.Team("preview-team", "owner");
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
        var path = $"/api/workspaces/{workspace}/works/{work}/previews";
        var publicPath = $"/api/works/{work}/previews";
        var profile = new ArtifactProfile("read", ["story"], [], ["next"],
            [new("ferry", "continue", "The ferry", 20, RouteId: "next")]);
        var declarations = new PackageDeclarations(profile);
        var package = new ProcessedPackage("index.html", new string('c', 64),
            [new("index.html", 8, new string('a', 64)), new("previews/ferry/index.html", 5, new string('b', 64))], 13);

        async Task<Guid> Upload()
        {
            var id = Guid.NewGuid();
            db.WorkReleases.Add(new WorkReleaseRecord
            {
                Id = id, WorkId = work, Sha256 = package.ArchiveSha256, StorageKey = $"releases/{id:N}",
                ArtifactJson = profile.ToJson(), IsValidated = true, CreatedAt = DateTimeOffset.UtcNow,
                ValidatedAt = DateTimeOffset.UtcNow
            });
            db.Set<ReleasePreviewRecord>().Add(ReleasePreviewRecord.From(id,
                Assert.Single(declarations.Samples), 0, package));
            db.ReleaseFiles.AddRange(package.Files.Select(f => new ReleaseFileRecord
            {
                ReleaseId = id, Path = f.Path, Bytes = f.Bytes, Sha256 = f.Sha256
            }));
            await db.SaveChangesAsync();
            await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(q => q.SetProperty(g => g.ActiveReleaseId, id));
            return id;
        }

        var release = await Upload();
        var draft = await Create(owner, path, release, "ferry");
        var version = Assert.Single(draft.Revisions);
        Assert.True(version.Available);
        Assert.Equal(release, (await db.PreviewRevisions.SingleAsync(r => r.Id == version.Id)).ReleaseId);
        Assert.Empty((await visitor.GetFromJsonAsync<ExploreCard[]>(publicPath))!);
        var active = await Item(await Publish(owner, path, draft, version.Id), HttpStatusCode.OK);
        var card = Assert.Single((await visitor.GetFromJsonAsync<ExploreCard[]>(publicPath))!);
        Assert.Equal("continue", card.Mode);
        Assert.Equal("next", card.RouteId);
        Assert.Null((await visitor.GetFromJsonAsync<DailyChallenge>("/api/explore/daily"))!.Challenge);
        var next = await Upload();
        Assert.Empty((await visitor.GetFromJsonAsync<ExploreCard[]>(publicPath))!);
        Assert.False((await owner.GetFromJsonAsync<PreviewList>(path))!.Items[0].Revisions[0].Available);
        Assert.Equal(HttpStatusCode.Conflict, (await Publish(owner, path, active, version.Id)).StatusCode);
        var updated = await Stage(owner, $"{path}/{active.Id}/revisions", new("project", next, StateToken: active.StateToken));
        var fresh = Assert.Single(updated.Revisions, r => r.Available);
        Assert.NotEqual(version.Sha256, fresh.Sha256);
        await Item(await Publish(owner, path, updated, fresh.Id), HttpStatusCode.OK);
        Assert.Equal(fresh.Id, Assert.Single((await visitor.GetFromJsonAsync<ExploreCard[]>(publicPath))!).RevisionId);
    }

    [PostgresFact]
    public async Task Final_slot_serializes_concurrent_uploads_including_unpublished_previews()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var owner = people.As("owner");
        var workspace = people.Accounts.Team("slots-team", "owner");
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
        var path = $"/api/workspaces/{workspace}/works/{work}/previews";
        var release = await Declare(db, work, [.. Enumerable.Range(1, 20).Select(i => $"preview-{i}")]);
        // An older slot from a previous release still counts even if no longer declared.
        db.Previews.Add(new PreviewRecord
        {
            Id = Guid.NewGuid(), WorkId = work, Slug = "previous", Slot = 1, StateToken = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        for (var i = 1; i < 19; i++)
            await Create(owner, path, release, $"preview-{i}");
        var responses = await Task.WhenAll(owner.PostAsJsonAsync(path, new PreviewDraft("project", release, "preview-19")),
            owner.PostAsJsonAsync(path, new PreviewDraft("project", release, "preview-20")));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        await TeamPeople.AssertProblemAsync(Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict),
            HttpStatusCode.Conflict, "preview-limit");
        var list = await owner.GetFromJsonAsync<PreviewList>(path);
        Assert.Equal(20, list!.Items.Count);
        var first = list.Items[0];
        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.DeleteAsync($"{path}/{first.Id}?stateToken={first.StateToken}")).StatusCode);
        var missing = list.Declarations.Single(d => list.Items.All(t => t.Slug != d.Slug));
        await Create(owner, path, release, missing.Slug);
        Assert.Equal(20, await db.PreviewRevisions.CountAsync());
    }

    [PostgresFact]
    public async Task Explore_shuffles_only_active_public_parents_in_rounds_and_filters_every_page()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var owner = people.As("owner");
        using var visitor = people.Anonymous();
        var workspace = people.Accounts.Team("shuffle-team", "owner");
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var eligible = new List<Guid>();
        foreach (var audience in new[] { WorkAudience.Public, WorkAudience.Public, WorkAudience.Private })
        {
            var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
            var path = $"/api/workspaces/{workspace}/works/{work}/previews";
            var release = await Declare(db, work, "first", "second", "later");
            if (audience == WorkAudience.Public) eligible.Add(work);
            foreach (var slug in new[] { "first", "second" })
            {
                var slot = await Create(owner, path, release, slug);
                await Item(await Publish(owner, path, slot, slot.Revisions[0].Id), HttpStatusCode.OK);
            }
            if (audience == WorkAudience.Private)
            {
                await db.Works.Where(g => g.Id == work)
                    .ExecuteUpdateAsync(set => set.SetProperty(g => g.Audience, WorkAudience.Private));
                Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/works/{work}/previews")).StatusCode);
                var draft = await Create(owner, path, release, "later");
                await TeamPeople.AssertProblemAsync(await Publish(owner, path, draft, draft.Revisions[0].Id),
                    HttpStatusCode.Conflict, "preview-conflict");
            }
        }
        var cards = new List<ExploreCard>();
        string? cursor = null;
        for (var i = 0; i < 4; i++)
        {
            var page = await visitor.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?limit=1" +
                (cursor is null ? "" : $"&cursor={cursor}"));
            var card = Assert.Single(page!.Items);
            Assert.Contains(card.WorkId, eligible);
            Assert.Equal("challenge", card.Mode);
            Assert.Null(card.Liked);
            cards.Add(card);
            cursor = page.NextCursor;
            Assert.Equal(i == 3, cursor is null);
        }
        Assert.Equal(4, cards.Select(c => c.PreviewId).Distinct().Count());
        Assert.NotEqual(cards[0].WorkId, cards[1].WorkId);
        Assert.NotEqual(cards[1].WorkId, cards[2].WorkId);
        await TeamPeople.AssertProblemAsync(await visitor.GetAsync("/api/explore?cursor=bad"),
            HttpStatusCode.BadRequest, "invalid-request");
        var daily = (await visitor.GetFromJsonAsync<DailyChallenge>("/api/explore/daily"))!;
        Assert.Contains(daily.Challenge!.WorkId, eligible);
        var again = (await owner.GetFromJsonAsync<DailyChallenge>("/api/explore/daily"))!;
        Assert.Equal((daily.Day, daily.Challenge.PreviewId), (again.Day, again.Challenge!.PreviewId));
        // The rest of that day has another one when its work is gone.
        eligible = [.. eligible.OrderBy(id => id != daily.Challenge.WorkId)];
        await db.Works.Where(g => g.Id == eligible[0])
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Equal(eligible[1],
            (await visitor.GetFromJsonAsync<DailyChallenge>("/api/explore/daily"))!.Challenge!.WorkId);
        var remaining = await owner.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore");
        Assert.Equal(2, remaining!.Items.Count);
        Assert.All(remaining.Items, c => Assert.Equal(eligible[1], c.WorkId));
        people.Accounts.Publishing(workspace, p => p with { Suspended = true });
        Assert.Empty((await visitor.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore"))!.Items);
    }

    [PostgresFact]
    public async Task Storage_delivery_retirement_and_erasure_apply_across_the_parent_and_previews()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var owner = people.As("owner");
        using var visitor = people.Anonymous();
        var workspace = people.Accounts.Team("storage-team", "owner");
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
        var path = $"/api/workspaces/{workspace}/works/{work}/previews";
        const int mb = 1024 * 1024;
        people.Accounts.Publish(workspace, limits: new() { ["retained_bytes_mb"] = 1, ["monthly_delivery_mb"] = 1 });
        var release = await Declare(db, work, "full");
        var previewBytes = await db.ReleaseFiles.Where(f => f.ReleaseId == release && f.Path != "index.html").SumAsync(f => f.Bytes);
        await db.ReleaseFiles.Where(f => f.ReleaseId == release && f.Path == "index.html")
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.Bytes, mb - previewBytes));
        var slot = await Create(owner, path, release, "full");
        Assert.Equal(mb, await RetainedStorage.UsedBytesAsync(db, workspace, default));
        var revision = slot.Revisions[0].Id;
        await Item(await Publish(owner, path, slot, revision), HttpStatusCode.OK);

        var now = DateTimeOffset.UtcNow;
        await db.KnowAsync("ws_other", "other");
        foreach (var subject in new[] { "reader", "other" })
        {
            db.PreviewCompletions.Add(new PreviewCompletionRecord
            {
                WorkId = work, PreviewId = slot.Id, RevisionId = revision, Subject = subject, CompletedAt = now
            });
            db.PreviewLaunches.Add(new PreviewLaunchRecord
            {
                Id = Guid.NewGuid(), WorkId = work, PreviewId = slot.Id, RevisionId = revision,
                Subject = subject, TicketHash = new string('a', 64), IssuedAt = now, ExpiresAt = now.AddMinutes(1)
            });
            db.Set<WorkComment>().Add(new WorkComment
            {
                WorkId = work, Id = Guid.NewGuid(), AuthorSubject = subject, Body = "Hi", State = "visible",
                CreatedAt = now
            });
            db.WorkLikes.Add(new WorkLikeRecord { WorkId = work, Subject = subject, CreatedAt = now });
        }
        await db.SaveChangesAsync();
        using var player = people.As("reader");
        var card = Assert.Single((await player.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore"))!.Items);
        Assert.True(card.Completed);
        Assert.True(card.Liked);
        Assert.Equal(2, card.Counts.Likes);
        Assert.Equal(2, card.Counts.Comments);
        await new PlayerDataEraser(db).EraseAsync(new PlayerDataScope("reader", null));
        Assert.Equal("other", (await db.PreviewCompletions.SingleAsync()).Subject);
        Assert.Equal("other", (await db.PreviewLaunches.SingleAsync()).Subject);
        Assert.Equal("other", (await db.Set<WorkComment>().SingleAsync(c => c.Body != null)).AuthorSubject);

        db.Downloads.Add(TestDownloads.Of(workspace, mb, now));
        await db.SaveChangesAsync();
        Assert.Empty((await visitor.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore"))!.Items);
        Assert.True(await new WorkRetirement(db).RetireAsync(work, now));
        Assert.False(await db.PreviewLaunches.AnyAsync());
        Assert.False(await db.Set<WorkComment>().AnyAsync());
        Assert.Equal("other", (await db.PreviewCompletions.SingleAsync()).Subject);
    }

    [PostgresFact]
    public async Task Workspace_keys_can_stage_but_need_the_publish_permission_to_change_publication()
    {
        static Dictionary<string, string?> Settings(string connection) => new()
        {
            ["ConnectionStrings:Database"] = connection
        };
        await using var people = await TeamPeople.CreateAsync((connection, subject, claims) =>
            new AyrportApiFactory(Settings(connection), configure: builder => builder.UseTestSubject(subject, claims)));
        using var owner = people.As("owner");
        var workspace = people.Accounts.Team("key-team", "owner");
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
        var path = $"/api/workspaces/{workspace}/works/{work}/previews";
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        using var writer = host.ClientFor(await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write));
        using var publisher = host.ClientFor(await TestKeys.MakeAsync(owner, workspace, AgentScopes.All));
        var parent = $"/api/workspaces/{workspace}/works/{work}";
        var details = await publisher.GetFromJsonAsync<JsonElement>(parent);
        var token = details.GetProperty("stateToken").GetString();
        var achievements = new[] { new { id = "preview_first", name = "First win", hidden = false } };
        var saved = await publisher.PutAsJsonAsync(parent + "/achievements", new { stateToken = token, achievements });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        await TeamPeople.AssertProblemAsync(await publisher.PutAsJsonAsync(parent + "/achievements",
            new { stateToken = token, achievements = Array.Empty<object>() }), HttpStatusCode.Conflict, "work-conflict");
        var draft = await Create(writer, path, await Declare(db, work, "challenge"), "challenge");
        Assert.Single((await publisher.GetFromJsonAsync<PreviewList>(path))!.Items);
        var revision = draft.Revisions[0].Id;
        Assert.Equal(HttpStatusCode.Forbidden, (await Publish(writer, path, draft, revision)).StatusCode);
        var live = await Item(await Publish(publisher, path, draft, revision), HttpStatusCode.OK);
        Assert.Equal(revision, live.ActiveRevisionId);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await publisher.DeleteAsync($"{path}/{live.Id}?stateToken={live.StateToken}")).StatusCode);
    }
}
