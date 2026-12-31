using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Format;
using Ayrport.Infrastructure.Database;
using Ayrport.Infrastructure.Works;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Ayrport.Tests.Media.WorkMediaApi;

namespace Ayrport.Tests.Publishing;

/// <summary>A project that somebody writes in Studio, and the versions that the server makes of it.</summary>
public sealed class ProjectVersionsPostgresTests
{
    private const string Page = "<!doctype html><h1>Evening light</h1>";

    /// <summary>What a maker writes about a small work. The rest, the server knows.</summary>
    private static JsonObject List(string version = "1.0.0", Action<JsonObject>? change = null)
    {
        var list = JsonSerializer.SerializeToNode(new
        {
            version, title = "Evening light", description = "A lamp in a window.", language = "en",
            creators = new[] { new { name = "Mara Example" } }, entry = "index.html"
        })!.AsObject();
        change?.Invoke(list);
        return list;
    }

    private static JsonElement Project(string list, string? sha256 = null)
    {
        var files = new List<object>
            { new { path = "ayr.json", text = list }, new { path = "index.html", text = Page }, new { path = "poem.txt", text = "Rain" } };
        if (sha256 is not null) files.Add(new { path = "sounds/rain.bin", sha256 });
        return JsonSerializer.SerializeToElement(new { kit = "artifact-v1", recipe = "static-v1", files });
    }

    private static string Studio(WorkMediaApi api, Guid work) => $"/api/workspaces/{api.WorkspaceId}/works/{work}";

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }
    }

    private static async Task<string> Refused(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        using (response)
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal((status, code), (response.StatusCode, problem.GetProperty("code").GetString()));
            return problem.TryGetProperty("detail", out var detail) ? detail.GetString()! : "";
        }
    }

    private static Task<HttpResponseMessage> Save(WorkMediaApi api, Guid work, JsonElement content, Guid? revision, string[] files,
        long counter = 0) =>
        api.SendAsync(HttpMethod.Put, Studio(api, work) + "/draft", Owner, JsonContent.Create(new { content, revision, files }),
            request => request.Headers.Add("If-Ayrport-Release-Revision", counter.ToString()));

    private static Task<HttpResponseMessage> Make(WorkMediaApi api, Guid work, Guid revision, long releaseRevision = 0,
        string subject = Owner) =>
        api.SendAsync(HttpMethod.Post, Studio(api, work) + "/versions", subject,
            JsonContent.Create(new { revision, releaseRevision = releaseRevision.ToString() }));

    /// <summary>A new title with this project.</summary>
    private static async Task<(Guid Id, Guid Revision)> TitleAsync(WorkMediaApi api, JsonElement project)
    {
        var made = await Read<JsonElement>(await api.SendAsync(HttpMethod.Post, $"/api/workspaces/{api.WorkspaceId}/works", Owner,
            JsonContent.Create(new { title = "Evening light", initialDraft = project }),
            request => request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString())));
        var id = made.GetProperty("id").GetGuid();
        return (id, (await Read<WorkDraft>(await api.GetAsync(Studio(api, id) + "/draft", Owner))).Revision);
    }

    /// <summary>The isolated check of the server, until it has an answer about this upload.</summary>
    private static async Task<UploadView> CheckedAsync(WorkMediaApi api, Guid upload)
    {
        using var worker = ActivatorUtilities.CreateInstance<LocalProcessingWorker>(api.Services);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await worker.StartAsync(default);
        try
        {
            while (true)
            {
                var status = await Read<UploadView>(await api.GetAsync($"/api/workspaces/{api.WorkspaceId}/uploads/{upload}", Owner));
                if (status.Status is "Ready" or "Failed") return status;
                await Task.Delay(250, timeout.Token);
            }
        }
        finally { await worker.StopAsync(default); }
    }

    private static void AssertDownload(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Cross-Origin-Resource-Policy")));
        Assert.Contains("sandbox", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
    }

    [PostgresFact]
    public async Task A_starter_and_title_are_created_together_and_retry_preserves_the_shared_draft()
    {
        await using var api = await StartAsync();
        var path = $"/api/workspaces/{api.WorkspaceId}/works";
        var project = Project(List().ToJsonString());
        var body = new { title = "Snow line", initialDraft = project };
        var requestId = Guid.NewGuid().ToString();
        using var disabled = await api.SendAsync(HttpMethod.Post, path, Owner, JsonContent.Create(body),
            request => request.Headers.Add("Idempotency-Key", requestId));
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);

        await using var server = api.KeyServer(settings: new() { ["Projects:Enabled"] = "true" });
        await using var host = server.WithWebHostBuilder(builder => builder.UseTestSubject(Owner));
        using var client = host.CreateClient();
        using var key = server.ClientFor(await TestKeys.MakeAsync(client, api.WorkspaceId, AgentScopes.Read, AgentScopes.Write));
        key.DefaultRequestHeaders.Add("Idempotency-Key", requestId);
        Assert.Equal(HttpStatusCode.NotFound, (await key.PostAsJsonAsync(path, body)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, body)).StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key", requestId);
        // Nothing to go on from, and a file that this title doesn't have.
        foreach (var wrong in new[] { Project(" "), Project("{}", new string('a', 64)) })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, body with { initialDraft = wrong })).StatusCode);

        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["retained_bytes_mb"] = 0 });
        await Refused(await client.PostAsJsonAsync(path, body), HttpStatusCode.PaymentRequired, "storage-quota-exceeded");
        Assert.False(await api.DbAsync(db => db.Works.AnyAsync()));
        Assert.False(await api.DbAsync(db => db.WorkDrafts.AnyAsync()));

        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["games"] = 1 });
        async Task<Guid> Create() => (await Read<JsonElement>(await client.PostAsJsonAsync(path, body))).GetProperty("id").GetGuid();
        var id = await Create();
        var title = $"{path}/{id}";
        var draft = await Read<WorkDraft>(await client.GetAsync(title + "/draft"));
        Assert.True(JsonElement.DeepEquals(project, draft.Content));
        Assert.Null(draft.ReleaseId);
        Assert.Empty(draft.Files);
        using var change = new HttpRequestMessage(HttpMethod.Put, title + "/draft")
            { Content = JsonContent.Create(new { content = Project("{}"), revision = draft.Revision, files = Array.Empty<string>() }) };
        change.Headers.Add("If-Ayrport-Release-Revision", "0");
        var edit = await Read<SavedDraft>(await client.SendAsync(change));
        Assert.Equal(id, await Create());
        Assert.Equal(edit.Revision, (await Read<WorkDraft>(await client.GetAsync(title + "/draft"))).Revision);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(path, body with { initialDraft = Project("{}") })).StatusCode);
    }

    [PostgresFact]
    public async Task A_version_is_made_of_what_its_maker_saw_and_keeps_that_across_later_edits()
    {
        await using var api = await StartAsync(projects: true);
        var (id, first) = await TitleAsync(api, Project(List().ToJsonString()));
        byte[] sound = [0, 128, 240, 255];
        var sha = Convert.ToHexStringLower(SHA256.HashData(sound));
        var asset = $"{Studio(api, id)}/draft/files/{sha}";
        var project = Project(List().ToJsonString(), sha);
        Assert.Equal(HttpStatusCode.Conflict, (await Save(api, id, project, first, [sha])).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await api.SendAsync(HttpMethod.Put, asset, Owner, new ByteArrayContent(sound))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(api, id, project, first, [])).StatusCode);
        var edit = (await Read<SavedDraft>(await Save(api, id, project, first, [sha]))).Revision;

        // Neither what somebody saw before nor beside another version.
        await Refused(await Make(api, id, first), HttpStatusCode.Conflict, "draft-conflict");
        await Refused(await Make(api, id, edit, releaseRevision: 1), HttpStatusCode.Conflict, "draft-conflict");
        await Refused(await Make(api, id, edit, subject: Viewer), HttpStatusCode.Forbidden, "publisher-role-required");
        await Refused(await Make(api, id, edit, subject: Stranger), HttpStatusCode.NotFound, "not-found");
        Assert.False(await api.DbAsync(db => db.ProjectSources.AnyAsync()));

        var before = await api.DbAsync(db => RetainedStorage.UsedBytesAsync(db, api.WorkspaceId, default));
        var upload = await Read<UploadView>(await Make(api, id, edit));
        Assert.Equal(("Pending", id), (upload.Status, upload.WorkId));
        Assert.Equal(upload.Id, (await Read<UploadView>(await Make(api, id, edit))).Id);
        // The project counts twice now, its file once.
        Assert.Equal(before * 2 - sound.Length, await api.DbAsync(db => RetainedStorage.UsedBytesAsync(db, api.WorkspaceId, default)));
        var source = $"{Studio(api, id)}/releases/{upload.Id}/source";
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(source, Owner)).StatusCode);

        // An editor can take the file out while the version is checked, without changing the version.
        var newer = (await Read<SavedDraft>(await Save(api, id, Project("{}"), edit, []))).Revision;
        async Task<int> SweepAsync()
        {
            await api.DbAsync(db => db.WorkDraftFiles.ExecuteUpdateAsync(set =>
                set.SetProperty(f => f.ExpiresAt, DateTimeOffset.UtcNow.AddHours(-2))));
            return await api.Services.GetRequiredService<DraftFileCleanup>().SweepAsync(default);
        }
        Assert.Equal(0, await SweepAsync());
        var ready = await CheckedAsync(api, upload.Id);
        Assert.Equal(("Ready", upload.Id, "1.0.0"), (ready.Status, ready.ReleaseId, ready.Version));
        Assert.Equal(sha, await api.DbAsync(db => db.ReleaseFiles.Where(f => f.ReleaseId == upload.Id && f.Path == "sounds/rain.bin")
            .Select(f => f.Sha256).SingleAsync()));

        // What it was made from is for editors only, and never for a key.
        await using var server = api.KeyServer(settings: new() { ["Projects:Enabled"] = "true" });
        await using var host = server.WithWebHostBuilder(builder => builder.UseTestSubject(Owner));
        using var client = host.CreateClient();
        using var key = server.ClientFor(await TestKeys.MakeAsync(client, api.WorkspaceId, AgentScopes.Read, AgentScopes.Write));
        foreach (var address in new[] { source, asset, Studio(api, id) + "/draft" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(address, Viewer)).StatusCode);
            Assert.False((await key.GetAsync(address)).IsSuccessStatusCode);
        }
        Assert.False((await key.PostAsJsonAsync(Studio(api, id) + "/versions", new { revision = newer, releaseRevision = 1 }))
            .IsSuccessStatusCode);
        using var export = await api.GetAsync(source, Owner);
        AssertDownload(export);
        var saved = (await export.Content.ReadFromJsonAsync<ProjectSource>())!;
        Assert.Equal((edit, "static-v1", sha), (saved.Revision, saved.Compiler, Assert.Single(saved.Files)));
        Assert.True(JsonElement.DeepEquals(project, saved.Content));
        Assert.Equal(await api.DbAsync(db => db.WorkReleases.Select(r => r.Sha256).SingleAsync()), saved.OutputSha256);
        using var original = await api.GetAsync(asset, Owner);
        AssertDownload(original);
        Assert.Equal("application/octet-stream", original.Content.Headers.ContentType!.MediaType);
        Assert.Equal(sound, await original.Content.ReadAsByteArrayAsync());

        // The draft goes on from it, and what it keeps goes with it.
        Assert.Equal(HttpStatusCode.Conflict, (await Save(api, id, saved.Content, newer, saved.Files)).StatusCode);
        var reopened = (await Read<SavedDraft>(await Save(api, id, saved.Content, newer, saved.Files, counter: 1))).Revision;
        Assert.Equal(sha, Assert.Single((await Read<WorkDraft>(await api.GetAsync(Studio(api, id) + "/draft", Owner))).Files));
        await Read<SavedDraft>(await Save(api, id, Project("{}"), reopened, [], counter: 1));
        Assert.True((await api.SendAsync(HttpMethod.Delete, $"{Studio(api, id)}/releases/{upload.Id}", Owner)).IsSuccessStatusCode);
        Assert.False(await api.DbAsync(db => db.ProjectSources.AnyAsync()));
        Assert.False(await api.DbAsync(db => db.ProjectSourceFiles.AnyAsync()));
        Assert.Equal(1, await SweepAsync());
    }

    [PostgresFact]
    public async Task What_the_server_knows_a_maker_need_not_write()
    {
        await using var api = await StartAsync(projects: true);
        var (id, revision) = await TitleAsync(api, Project(List(change: list => list["color"] = "#ff8000").ToJsonString()));
        var upload = await Read<UploadView>(await Make(api, id, revision));
        Assert.Equal("Ready", (await CheckedAsync(api, upload.Id)).Status);
        var release = await api.DbAsync(db => db.WorkReleases.AsNoTracking().SingleAsync());
        var says = release.Contents!;
        Assert.Equal((id, "cover.png", "A plain color.", ContentRating.Unknown.Audience),
            (says.Id, says.Cover.File, says.Cover.Alt, says.Content.Audience));
        var cover = PlainCover.Draw("#ff8000");
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(cover)), release.CoverSha256);
        // Until one is active, the newest version says what the title is.
        var work = await api.WorkAsync(id);
        Assert.Equal((id, "Evening light", "A lamp in a window.", (Guid?)null),
            (work.FileId, work.Title, work.Description, work.ActiveReleaseId));

        // A title that came as a file keeps the ID of the file.
        var other = await api.CreateWorkAsync(WorkAudience.Private, published: false);
        var known = (await api.WorkAsync(other)).FileId;
        Assert.NotEqual(other, known);
        revision = (await Read<SavedDraft>(await Save(api, other, Project(List("1.1.0").ToJsonString()), null, [], counter: 1))).Revision;
        upload = await Read<UploadView>(await Make(api, other, revision, releaseRevision: 1));
        Assert.Equal("Ready", (await CheckedAsync(api, upload.Id)).Status);
        Assert.Equal(known, (await api.DbAsync(db => db.WorkReleases.AsNoTracking().SingleAsync(r => r.Id == upload.Id))).Contents!.Id);
    }

    [Theory]
    [InlineData("a work", "LIST-1")]
    [InlineData("""{ "version": "1.0.0", "version": "1.0.0" }""", "LIST-1")]
    [InlineData("""{ "version": "1.0.0" }""", "about “/title” (LIST-2)")]
    [InlineData("start.html", "about “start.html” (LIST-")]
    [InlineData("moon.png", "about “moon.png” (LIST-")]
    public async Task What_the_format_refuses_is_said_with_its_reason_and_place(string list, string expected)
    {
        if (list.EndsWith(".html", StringComparison.Ordinal)) list = List(change: says => says["entry"] = list).ToJsonString();
        if (list.EndsWith(".png", StringComparison.Ordinal))
            list = List(change: says => says["cover"] = new JsonObject { ["file"] = list, ["alt"] = "A moon" }).ToJsonString();
        var parts = ProjectParts.Of(Project(list), Guid.NewGuid(), (_, _) => throw new InvalidOperationException());
        var refusal = ProjectParts.Refusal(await Assert.ThrowsAsync<AyrException>(() => AyrPack.CheckAsync(parts)));
        Assert.True(refusal.Status == 400 && refusal.Message.Contains(expected), refusal.Message);
    }

    [PostgresFact]
    public async Task What_can_not_become_a_version_leaves_nothing_behind()
    {
        await using var api = await StartAsync(projects: true);
        var (id, revision) = await TitleAsync(api, Project("a work"));
        async Task<string> Tried(JsonElement project)
        {
            revision = (await Read<SavedDraft>(await Save(api, id, project, revision, []))).Revision;
            return await Refused(await Make(api, id, revision), HttpStatusCode.BadRequest, "invalid-request");
        }
        Assert.Contains("(LIST-1)", await Tried(Project("a tide")));
        Assert.Contains("“start.html”", await Tried(Project(List(change: says => says["entry"] = "start.html").ToJsonString())));

        // A build hasn't made anything yet, or there is only what says what it is.
        var list = new { path = "ayr.json", text = List().ToJsonString() };
        foreach (var (recipe, files) in new[] { ("web-v1", new[] { new { path = "index.html", text = Page }, list }),
            ("static-v1", [list]) })
            Assert.Contains("isn't ready", await Tried(JsonSerializer.SerializeToElement(new { kit = "artifact-v1", recipe, files })));
        Assert.False(await api.DbAsync(db => db.ProjectSources.AnyAsync()));
        Assert.False(await api.DbAsync(db => db.WorkUploads.AnyAsync()));
        Assert.False(Directory.Exists(Path.Combine(api.Root, "uploads")));
    }

    [PostgresFact]
    public async Task A_version_is_never_replaced_and_the_same_one_again_adds_nothing()
    {
        await using var api = await StartAsync(projects: true);
        var (id, revision) = await TitleAsync(api, Project(List().ToJsonString()));
        // Two tabs at once make one version.
        var both = await Task.WhenAll(Make(api, id, revision), Make(api, id, revision));
        var upload = Assert.Single(await api.DbAsync(db => db.WorkUploads.Select(u => u.Id).ToListAsync()));
        Assert.Contains(both, response => response.StatusCode == HttpStatusCode.Accepted);
        foreach (var response in both.Where(response => response.StatusCode != HttpStatusCode.Accepted))
            await Refused(response, HttpStatusCode.Conflict, "upload-in-progress");
        Assert.Equal("Ready", (await CheckedAsync(api, upload)).Status);

        // Its draft goes on from there, because nobody touched it meanwhile.
        var again = await Read<UploadView>(await Make(api, id, revision, releaseRevision: 1));
        Assert.Equal((upload, "Ready"), ((await CheckedAsync(api, again.Id)).ReleaseId, (await CheckedAsync(api, again.Id)).Status));
        Assert.Equal(upload, Assert.Single(await api.DbAsync(db => db.WorkReleases.Select(r => r.Id).ToListAsync())));
        Assert.Equal(upload, Assert.Single(await api.DbAsync(db => db.ProjectSources.Select(s => s.Id).ToListAsync())));

        var night = Project(List(change: says => says["title"] = "Night").ToJsonString());
        revision = (await Read<SavedDraft>(await Save(api, id, night, revision, [], counter: 1))).Revision;
        Assert.Contains("1.0.0", await Refused(await Make(api, id, revision, releaseRevision: 1), HttpStatusCode.BadRequest,
            "invalid-request"));
    }

    [PostgresFact]
    public async Task What_fails_or_expires_releases_its_storage_and_keeps_the_editable_draft()
    {
        await using var api = await StartAsync(projects: true);
        var (id, revision) = await TitleAsync(api, Project(List().ToJsonString()));
        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["retained_bytes_mb"] = 0 });
        await Refused(await Make(api, id, revision), HttpStatusCode.PaymentRequired, "storage-quota-exceeded");
        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["upload_bytes_mb"] = 0 });
        await Refused(await Make(api, id, revision), HttpStatusCode.RequestEntityTooLarge, "upload-too-large");
        Assert.False(await api.DbAsync(db => db.ProjectSources.AnyAsync()));

        api.Accounts.Publish(api.WorkspaceId);
        await Read<UploadView>(await Make(api, id, revision));
        var now = DateTimeOffset.UtcNow;
        Assert.Single(await api.DbAsync(db => new RetentionRepository(db).ExpireUploadsAsync(now.AddMinutes(1), now, default)));
        Assert.False(await api.DbAsync(db => db.ProjectSources.AnyAsync()));
        Assert.Equal(revision, await api.DbAsync(db => db.WorkDrafts.Select(d => d.Revision).SingleAsync()));
    }
}
