using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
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

/// <summary>A draft that somebody writes in Studio, and the versions that they pack of it.</summary>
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
        return JsonSerializer.SerializeToElement(new { files });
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

    /// <summary>The version that Studio packs in the browser, where somebody has chosen a cover.</summary>
    private static async Task<byte[]> PackAsync(JsonElement project, Guid id, byte[]? sound = null)
    {
        var parts = ProjectParts.Of(project, (path, _) => AyrPart.Of(path, sound!));
        var list = JsonNode.Parse(WorkProject.Text(project, WorkProject.Contents)!)!.AsObject();
        list["id"] ??= id.ToString("D");
        list["cover"] = new JsonObject { ["file"] = PlainCover.Name, ["alt"] = "A plain color." };
        parts.Add(AyrPart.Of(PlainCover.Name, PlainCover.Draw(null)));
        parts[parts.FindIndex(part => part.Name == WorkProject.Contents)] =
            AyrPart.Of(WorkProject.Contents, Encoding.UTF8.GetBytes(list.ToJsonString()));
        using var file = new MemoryStream();
        await AyrPack.WriteAsync(parts, file);
        return file.ToArray();
    }

    private static Task<HttpResponseMessage> Send(WorkMediaApi api, Guid work, Guid draft, byte[] file, string subject = Owner)
    {
        var body = new ByteArrayContent(file);
        body.Headers.ContentType = new(AyrFile.MediaType);
        return api.SendAsync(HttpMethod.Post, $"/api/workspaces/{api.WorkspaceId}/uploads?work={work}&draft={draft}", subject, body);
    }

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
    public async Task A_title_and_its_first_draft_are_created_together_and_a_retry_preserves_the_draft()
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
    public async Task A_version_is_of_the_draft_that_its_maker_packed_and_keeps_that_across_later_edits()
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
        var file = await PackAsync(project, id, sound);

        // Not of what somebody saw before, nor by somebody who only looks.
        await Refused(await Send(api, id, first, file), HttpStatusCode.Conflict, "draft-conflict");
        await Refused(await Send(api, id, edit, file, Viewer), HttpStatusCode.Forbidden, "publisher-role-required");
        await Refused(await Send(api, id, edit, file, Stranger), HttpStatusCode.NotFound, "not-found");
        using (var nameless = await api.SendAsync(HttpMethod.Post, $"/api/workspaces/{api.WorkspaceId}/uploads?draft={edit}", Owner,
            new ByteArrayContent(file) { Headers = { ContentType = new(AyrFile.MediaType) } }))
            Assert.Equal(HttpStatusCode.BadRequest, nameless.StatusCode);
        Assert.False(await api.DbAsync(db => db.WorkUploads.AnyAsync()));

        var upload = await Read<UploadView>(await Send(api, id, edit, file));
        Assert.Equal(("Pending", id), (upload.Status, upload.WorkId));
        var ready = await CheckedAsync(api, upload.Id);
        Assert.Equal(("Ready", upload.Id, "1.0.0"), (ready.Status, ready.ReleaseId, ready.Version));
        Assert.Equal(sha, await api.DbAsync(db => db.ReleaseFiles.Where(f => f.ReleaseId == upload.Id && f.Path == "sounds/rain.bin")
            .Select(f => f.Sha256).SingleAsync()));

        // The same draft goes on from its version, because nobody touched it meanwhile.
        var draft = await Read<WorkDraft>(await api.GetAsync(Studio(api, id) + "/draft", Owner));
        Assert.Equal((edit, upload.Id, "1"), (draft.Revision, draft.ReleaseId, draft.ReleaseRevision));
        // What is taken out of it later stays in the version.
        await Read<SavedDraft>(await api.SendAsync(HttpMethod.Put, Studio(api, id) + "/draft", Owner,
            JsonContent.Create(new { content = Project("{}"), releaseId = draft.ReleaseId, revision = edit, files = Array.Empty<string>() }),
            request => request.Headers.Add("If-Ayrport-Release-Revision", "1")));
        await api.DbAsync(db => db.WorkDraftFiles.ExecuteUpdateAsync(set => set.SetProperty(f => f.ExpiresAt, DateTimeOffset.UtcNow.AddHours(-2))));
        Assert.Equal(1, await api.Services.GetRequiredService<DraftFileCleanup>().SweepAsync(default));
        Assert.Equal(file, await File.ReadAllBytesAsync(Path.Combine(api.Root, "releases", upload.Id.ToString("N"), ReleasePackages.Work)));

        // What somebody is writing is for editors only, and never for a key.
        await using var server = api.KeyServer(settings: new() { ["Projects:Enabled"] = "true" });
        await using var host = server.WithWebHostBuilder(builder => builder.UseTestSubject(Owner));
        using var client = host.CreateClient();
        using var key = server.ClientFor(await TestKeys.MakeAsync(client, api.WorkspaceId, AgentScopes.Read, AgentScopes.Write));
        foreach (var address in new[] { asset, Studio(api, id) + "/draft" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(address, Viewer)).StatusCode);
            Assert.False((await key.GetAsync(address)).IsSuccessStatusCode);
        }
    }

    [PostgresFact]
    public async Task A_file_of_a_draft_is_only_ever_a_download()
    {
        await using var api = await StartAsync(projects: true);
        var (id, _) = await TitleAsync(api, Project(List().ToJsonString()));
        var page = Encoding.UTF8.GetBytes("<script>alert(1)</script>");
        var asset = $"{Studio(api, id)}/draft/files/{Convert.ToHexStringLower(SHA256.HashData(page))}";
        Assert.Equal(HttpStatusCode.NoContent, (await api.SendAsync(HttpMethod.Put, asset, Owner, new ByteArrayContent(page))).StatusCode);
        using var original = await api.GetAsync(asset, Owner);
        AssertDownload(original);
        Assert.Equal("application/octet-stream", original.Content.Headers.ContentType!.MediaType);
        Assert.Equal(page, await original.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("a work", "LIST-1")]
    [InlineData("""{ "version": "1.0.0", "version": "1.0.0" }""", "LIST-1")]
    [InlineData("""{ "title": "Tide" }""", "about “/entry” (LIST-2)")]
    [InlineData("start.html", "about “start.html” (LIST-")]
    public async Task What_the_format_refuses_is_said_with_its_reason_and_place(string list, string expected)
    {
        if (list.EndsWith(".html", StringComparison.Ordinal)) list = List(change: says => says["entry"] = list).ToJsonString();
        var parts = ProjectParts.Of(Project(list), (_, _) => throw new InvalidOperationException());
        ProjectParts.LeaveOutWords(parts, list, Guid.NewGuid());
        var refusal = ProjectParts.Refusal(await Assert.ThrowsAsync<AyrException>(() => AyrPack.CheckAsync(parts)));
        Assert.True(refusal.Status == 400 && refusal.Message.Contains(expected), refusal.Message);
    }

    [PostgresFact]
    public async Task A_version_is_never_replaced_and_what_fails_keeps_the_draft()
    {
        await using var api = await StartAsync(projects: true);
        var project = Project(List().ToJsonString());
        var (id, revision) = await TitleAsync(api, project);
        var file = await PackAsync(project, id);
        var upload = await Read<UploadView>(await Send(api, id, revision, file));
        Assert.Equal("Ready", (await CheckedAsync(api, upload.Id)).Status);
        var again = await CheckedAsync(api, (await Read<UploadView>(await Send(api, id, revision, file))).Id);
        Assert.Equal((upload.Id, "Ready"), (again.ReleaseId, again.Status));

        var night = Project(List(change: says => says["title"] = "Night").ToJsonString());
        revision = (await Read<SavedDraft>(await Save(api, id, night, revision, [], counter: 1))).Revision;
        var refused = await CheckedAsync(api, (await Read<UploadView>(await Send(api, id, revision, await PackAsync(night, id)))).Id);
        Assert.Equal(("Failed", PackageRejections.VersionExists), (refused.Status, refused.ErrorCode));
        // A file of another work, which somebody opened here without giving it the title's id.
        refused = await CheckedAsync(api, (await Read<UploadView>(await Send(api, id, revision, await PackAsync(night, Guid.NewGuid())))).Id);
        Assert.Equal(("Failed", PackageRejections.OtherWork), (refused.Status, refused.ErrorCode));
        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["upload_bytes_mb"] = 0 });
        await Refused(await Send(api, id, revision, file), HttpStatusCode.RequestEntityTooLarge, "upload-too-large");
        Assert.Equal(revision, await api.DbAsync(db => db.WorkDrafts.Select(d => d.Revision).SingleAsync()));
        Assert.Equal(upload.Id, Assert.Single(await api.DbAsync(db => db.WorkReleases.Select(r => r.Id).ToListAsync())));
    }
}
