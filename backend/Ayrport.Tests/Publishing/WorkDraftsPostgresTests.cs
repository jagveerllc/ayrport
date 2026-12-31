using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Ayrport.Tests.Media.GameMediaApi;

namespace Ayrport.Tests.Publishing;

/// <summary>What the editors of a title are writing: one draft, which nobody overwrites by accident, with its files.</summary>
public sealed class WorkDraftsPostgresTests
{
    private const string Colleague = "media-colleague";
    private static readonly byte[] Picture = Encoding.UTF8.GetBytes("not checked, so it is only ever a download");

    private static string Draft(GameMediaApi api, Guid game) => $"/api/workspaces/{api.WorkspaceId}/games/{game}/draft";
    private static string Sha(byte[] file) => Convert.ToHexStringLower(SHA256.HashData(file));

    private static object Content(string text, string[]? hashes = null)
    {
        var files = new List<object> { new { path = "index.html", text } };
        foreach (var sha256 in hashes ?? []) files.Add(new { path = $"files/{sha256}.bin", sha256 });
        return new { kit = "artifact-v1", recipe = "static-v1", files };
    }

    private static Task<HttpResponseMessage> Save(GameMediaApi api, Guid game, string text, Guid? revision, string subject = Owner,
        string[]? files = null, Guid? releaseId = null, int counter = 1) =>
        api.SendAsync(HttpMethod.Put, Draft(api, game), subject,
            JsonContent.Create(new { content = Content(text, files), releaseId, revision, files }),
            request => request.Headers.Add("If-Ayrport-Release-Revision", counter.ToString()));

    private static Task<HttpResponseMessage> DeleteDraft(GameMediaApi api, Guid game, Guid revision) =>
        api.SendAsync(HttpMethod.Delete, $"{Draft(api, game)}?revision={revision}", Owner,
            configure: request => request.Headers.Add("If-Ayrport-Release-Revision", "1"));

    private static async Task<Guid> Revision(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetGuid();
        }
    }

    private static async Task Refused(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        using (response)
            Assert.Equal((status, code), (response.StatusCode,
                (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()));
    }

    private static Task<HttpResponseMessage> Send(GameMediaApi api, Guid game, byte[] file, string? sha = null) =>
        api.SendAsync(HttpMethod.Put, $"{Draft(api, game)}/files/{sha ?? Sha(file)}", Owner, new ByteArrayContent(file));

    [PostgresFact]
    public async Task Editors_share_one_draft_and_nobody_writes_over_it_unseen()
    {
        await using var api = await StartAsync(projects: true);
        api.Accounts.Join(api.WorkspaceId, Colleague, WorkspaceRole.Member);
        var story = await api.CreateGameAsync(GameAudience.Public, published: true);
        using (var none = await api.GetAsync(Draft(api, story), Owner))
            Assert.Equal(HttpStatusCode.NoContent, none.StatusCode);

        var release = (await api.GameAsync(story)).ActiveReleaseId!.Value;
        var first = await Revision(await Save(api, story, "one", null, releaseId: release));
        // Two people had it open. The second learns about the first one's words, and can then decide.
        await Refused(await Save(api, story, "two", null, Colleague), HttpStatusCode.Conflict, "draft-conflict");
        using (var read = await api.GetAsync(Draft(api, story), Colleague))
        {
            var draft = await read.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(("one", release, first), (draft.GetProperty("content").GetProperty("files")[0].GetProperty("text").GetString(),
                draft.GetProperty("releaseId").GetGuid(), draft.GetProperty("revision").GetGuid()));
        }
        var second = await Revision(await Save(api, story, "two", first, Colleague));
        Assert.NotEqual(first, second);
        await Refused(await DeleteDraft(api, story, first),
            HttpStatusCode.Conflict, "draft-conflict");

        // Only editors know of it, and a title that is made elsewhere has none.
        foreach (var other in new[] { Viewer, Stranger })
        {
            await Refused(await api.GetAsync(Draft(api, story), other), HttpStatusCode.NotFound, "not-found");
            await Refused(await Save(api, story, "x", second, other), HttpStatusCode.NotFound, "not-found");
        }
        var game = await api.CreateGameAsync(GameAudience.Team, published: false, story: true);
        await Refused(await Save(api, game, "x", null), HttpStatusCode.NotFound, "not-found");
        await Refused(await api.SendAsync(HttpMethod.Put, Draft(api, story), Owner, JsonContent.Create(new { content = "x", revision = second })),
            HttpStatusCode.BadRequest, "invalid-request");

        using (var deleted = await DeleteDraft(api, story, second))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        // It is gone, so whoever still has it open doesn't bring it back unasked.
        await Refused(await Save(api, story, "three", second), HttpStatusCode.Conflict, "draft-conflict");
    }

    [PostgresFact]
    public async Task A_title_without_versions_starts_at_zero_and_can_save_conditionally()
    {
        await using var api = await StartAsync(projects: true);
        var story = Guid.NewGuid();
        await api.DbAsync(async db =>
        {
            db.Games.Add(new GameRecord
            {
                Id = story, WorkspaceId = api.WorkspaceId, Title = "New story", Slug = "new-story",
                Description = "", Kind = "game", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        });
        var path = Draft(api, story);
        using var read = await api.GetAsync(path, Owner);
        Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        Assert.Equal("0", Assert.Single(read.Headers.GetValues("X-Ayrport-Release-Revision")));
        await Revision(await api.SendAsync(HttpMethod.Put, path, Owner,
            JsonContent.Create(new { content = Content("Opening") }),
            request => request.Headers.Add("If-Ayrport-Release-Revision", "0")));
    }

    [PostgresTheory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task The_release_guard_follows_commit_order_even_when_the_earlier_upload_finishes_last(int days)
    {
        await using var api = await StartAsync(projects: true);
        var story = await api.CreateGameAsync(GameAudience.Team, published: false);
        var path = Draft(api, story);
        const string header = "If-Ayrport-Release-Revision";
        Task<HttpResponseMessage> Write(string counter, string text, Guid? revision = null) =>
            api.SendAsync(HttpMethod.Put, path, Owner, JsonContent.Create(new { content = Content(text), revision }),
                request => request.Headers.Add(header, counter));
        Task<HttpResponseMessage> Delete(string counter, Guid revision) =>
            api.SendAsync(HttpMethod.Delete, $"{path}?revision={revision}", Owner,
                configure: request => request.Headers.Add(header, counter));

        var now = DateTimeOffset.UtcNow;
        var previous = now.AddDays(-2);
        await api.DbAsync(db => db.GameReleases.Where(r => r.GameId == story)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.CreatedAt, previous)));
        using var initial = await api.GetAsync(path, Owner);
        Assert.Equal(HttpStatusCode.NoContent, initial.StatusCode);
        Assert.Equal("1", Assert.Single(initial.Headers.GetValues("X-Ayrport-Release-Revision")));
        await Refused(await Write("-1", "invalid"), HttpStatusCode.BadRequest, "invalid-request");
        await Refused(await Write("0", "stale"), HttpStatusCode.Conflict, "draft-conflict");
        var first = await Revision(await Write("1", "keep"));

        // An upload can start on either side of the existing version and commit after the editor read it.
        var upload = Guid.NewGuid();
        await api.DbAsync(async db =>
        {
            db.GameReleases.Add(new GameReleaseRecord
            {
                Id = upload, GameId = story, ArtifactJson = ArtifactOutput.DefaultManifest,
                Sha256 = new string('b', 64), StorageKey = "releases/late",
                CreatedAt = previous.AddDays(days), IsValidated = true, ValidatedAt = now, InactiveSince = now
            });
            await db.SaveChangesAsync();
        });
        await Refused(await Write("1", "lost", first), HttpStatusCode.Conflict, "draft-conflict");
        await Refused(await Delete("1", first), HttpStatusCode.Conflict, "draft-conflict");
        using var read = await api.GetAsync(path, Owner);
        Assert.Equal("2", Assert.Single(read.Headers.GetValues("X-Ayrport-Release-Revision")));
        var draft = await read.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("1", draft.GetProperty("releaseRevision").GetString());
        Assert.Equal("keep", draft.GetProperty("content").GetProperty("files")[0].GetProperty("text").GetString());

        // Two tabs reconcile against the same pair. Only one may change it.
        var writes = await Task.WhenAll(Write("2", "one", first), Write("2", "two", first));
        await Refused(Assert.Single(writes, r => !r.IsSuccessStatusCode), HttpStatusCode.Conflict, "draft-conflict");
        var second = await Revision(Assert.Single(writes, r => r.IsSuccessStatusCode));

        // The bulk retention path, revalidation, and physical removal also invalidate an open editor.
        Assert.Equal(1, await api.DbAsync(db => new RetentionRepository(db).RemoveInactiveReleasesAsync(now, default)));
        await Refused(await Delete("2", second), HttpStatusCode.Conflict, "draft-conflict");
        await api.DbAsync(db => db.GameReleases.Where(r => r.Id == upload)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsValidated, true)));
        await Refused(await Write("3", "stale", second), HttpStatusCode.Conflict, "draft-conflict");
        await api.DbAsync(db => db.GameReleases.Where(r => r.Id == upload).ExecuteDeleteAsync());
        await Refused(await Delete("4", second), HttpStatusCode.Conflict, "draft-conflict");
        using var deleted = await Delete("5", second);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [PostgresFact]
    public async Task A_story_keeps_the_files_that_its_draft_names()
    {
        await using var api = await StartAsync(projects: true);
        var story = await api.CreateGameAsync(GameAudience.Team, published: false);
        var sha = Sha(Picture);
        await Refused(await Save(api, story, "a", null, files: [sha]), HttpStatusCode.Conflict, "draft-files-missing");
        await Refused(await Send(api, story, Picture, sha: new string('0', 64)), HttpStatusCode.BadRequest, "invalid-request");
        await Refused(await Save(api, story, "a", null, files: [new string('0', 64)]), HttpStatusCode.Conflict, "draft-files-missing");

        foreach (var _ in new[] { 1, 2 })
            using (var sent = await Send(api, story, Picture))
                Assert.Equal(HttpStatusCode.NoContent, sent.StatusCode);
        var revision = await Revision(await Save(api, story, "a", null, files: [sha]));
        using (var read = await api.GetAsync($"{Draft(api, story)}/files/{sha}", Owner))
        {
            Assert.Equal(Picture, await read.Content.ReadAsByteArrayAsync());
            Assert.Equal(("application/octet-stream", "attachment"),
                (read.Content.Headers.ContentType!.MediaType, read.Content.Headers.ContentDisposition!.DispositionType));
        }
        await Refused(await api.GetAsync($"{Draft(api, story)}/files/{sha}", Viewer), HttpStatusCode.NotFound, "not-found");

        // What never arrived whole goes at once, what the draft uses stays, and both count as storage until then.
        Task<int> Sweep() => api.Services.GetRequiredService<DraftFileCleanup>().SweepAsync(default);
        Assert.Equal(1, await Sweep());
        var draft = JsonSerializer.SerializeToUtf8Bytes(Content("a", [sha])).Length;
        Assert.Equal(Picture.Length + draft, await api.DbAsync(db => RetainedStorage.UsedBytesAsync(db, api.WorkspaceId, default)));

        // A version has it now. For an hour the next draft can use the file again without sending it.
        using (await DeleteDraft(api, story, revision)) { }
        Assert.Equal(0, await Sweep());
        revision = await Revision(await Save(api, story, "b", null, files: [sha]));
        await Revision(await Save(api, story, "c", revision, files: []));
        await api.DbAsync(db => db.WorkDraftFiles.ExecuteUpdateAsync(set => set.SetProperty(f => f.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        Assert.Equal(1, await Sweep());
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(api.Root, "drafts")));
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(Content("c")).Length, await api.DbAsync(db => RetainedStorage.UsedBytesAsync(db, api.WorkspaceId, default)));
    }

    [PostgresFact]
    public async Task A_project_drafts_base_version_survives_explicit_removal_and_inactive_expiry()
    {
        await using var api = await StartAsync(projects: true);
        var story = await api.CreateGameAsync(GameAudience.Team, published: false);
        var older = await api.DbAsync(async db =>
        {
            var release = new GameReleaseRecord
            {
                Id = Guid.NewGuid(), GameId = story, ArtifactJson = ArtifactOutput.DefaultManifest,
                Sha256 = new string('a', 64), StorageKey = "releases/older", IsValidated = true,
                CreatedAt = DateTimeOffset.UtcNow.AddDays(-1), ValidatedAt = DateTimeOffset.UtcNow.AddDays(-1)
            };
            db.GameReleases.Add(release);
            await db.SaveChangesAsync();
            return release.Id;
        });
        var path = $"/api/workspaces/{api.WorkspaceId}/games/{story}/releases/{older}";

        var revision = await Revision(await Save(api, story, "a", null, releaseId: older, counter: 2));
        await Refused(await api.SendAsync(HttpMethod.Delete, path, Owner), HttpStatusCode.Conflict, "draft-needs-version");
        await api.DbAsync(db => db.GameReleases.Where(r => r.Id == older)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.InactiveSince, DateTimeOffset.UtcNow.AddDays(-10))));
        Assert.Equal(0, await api.DbAsync(db => new RetentionRepository(db)
            .RemoveInactiveReleasesAsync(DateTimeOffset.UtcNow, default)));
        Assert.True(await api.DbAsync(db => db.GameReleases.AnyAsync(r => r.Id == older && r.IsValidated)));
        using (var unchanged = await api.GetAsync(Draft(api, story), Owner))
            Assert.Equal("2", Assert.Single(unchanged.Headers.GetValues("X-Ayrport-Release-Revision")));
        revision = await Revision(await Save(api, story, "a", revision, counter: 2));
        using (var deleted = await api.SendAsync(HttpMethod.Delete, path, Owner))
            Assert.True(deleted.IsSuccessStatusCode, await deleted.Content.ReadAsStringAsync());

        using (var changed = await api.GetAsync(Draft(api, story), Owner))
            Assert.Equal("3", Assert.Single(changed.Headers.GetValues("X-Ayrport-Release-Revision")));
        // It is gone, so the editor that still has it open sends all the files itself.
        await Refused(await Save(api, story, "b", revision, releaseId: older, counter: 3), HttpStatusCode.Conflict, "draft-files-missing");
        await Refused(await Save(api, story, "b", revision, releaseId: Guid.NewGuid(), counter: 3), HttpStatusCode.Conflict, "draft-files-missing");
    }

    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Waiting_writes_use_the_current_role_and_storage_limit(bool revoke)
    {
        await using var api = await StartAsync(projects: true);
        var story = await api.CreateGameAsync(GameAudience.Team, published: false);
        var revision = await Revision(await Save(api, story, "keep", null));
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        await using var hold = await db.Database.BeginTransactionAsync();
        await WorkspaceQuotaLock.AcquireAsync(db, api.WorkspaceId, default);

        List<Task<HttpResponseMessage>> writes = [Save(api, story, "longer", revision), Send(api, story, Picture)];
        if (revoke) writes.Add(DeleteDraft(api, story, revision));
        // All requests passed their initial check. Change Accounts before letting them acquire the quota lock.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted
                AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
            """).SingleAsync(timeout.Token) < writes.Count)
            await Task.Delay(25, timeout.Token);
        if (revoke) api.Accounts.Join(api.WorkspaceId, Owner, WorkspaceRole.Viewer);
        else api.Accounts.Publish(api.WorkspaceId, limits: new() { ["retained_bytes_mb"] = 0 });
        await hold.RollbackAsync();

        foreach (var response in await Task.WhenAll(writes))
            await Refused(response, revoke ? HttpStatusCode.NotFound : HttpStatusCode.PaymentRequired,
                revoke ? "not-found" : "storage-quota-exceeded");
        Assert.Equal(revision, (await db.WorkDrafts.SingleAsync()).Revision);
        Assert.False(await db.WorkDraftFiles.AnyAsync());
    }

    [PostgresFact]
    public async Task A_full_workspace_can_still_shorten_its_draft()
    {
        await using var api = await StartAsync(projects: true);
        var story = await api.CreateGameAsync(GameAudience.Team, published: false);
        var revision = await Revision(await Save(api, story, "long enough", null));
        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["retained_bytes_mb"] = 0 });
        await Refused(await Save(api, story, "longer than before", revision), HttpStatusCode.PaymentRequired, "storage-quota-exceeded");
        await Refused(await Send(api, story, Picture), HttpStatusCode.PaymentRequired, "storage-quota-exceeded");
        await Revision(await Save(api, story, "short", revision));
    }
}
