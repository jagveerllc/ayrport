using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Format;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Publishing;

/// <summary>
/// The way of a file from the request through the local processor, which is a program of its own, to a version. A work that a
/// moderator hid takes none, and one that was there before never becomes its active version: otherwise bytes no moderator saw
/// could go live once it is lifted.
/// </summary>
public sealed class UploadedFilesPostgresTests
{
    [PostgresFact]
    public async Task A_file_becomes_a_title_with_its_cover_and_what_people_and_editors_download()
    {
        await using var api = await WorkMediaApi.StartAsync();
        var picture = TestImages.Png(1200, 675);
        var file = CheckedFiles.Work(Guid.NewGuid(), title: "Paper boat", cover: picture, source: "the project"u8.ToArray());

        using var response = await UploadAsync(api, file);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var status = response.Headers.Location!.OriginalString;
        Assert.StartsWith($"/api/workspaces/{api.WorkspaceId}/uploads/", status);
        Assert.Equal("Pending", (await response.Content.ReadFromJsonAsync<UploadView>())!.Status);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(status, WorkMediaApi.Viewer)).StatusCode);
        await ProcessAsync(api);

        var upload = await StatusAsync(api, status);
        Assert.Equal(("Ready", "1.0.0", (Guid?)upload.Id, null), (upload.Status, upload.Version, upload.ReleaseId, upload.ErrorCode));
        var work = await api.WorkAsync(upload.WorkId!.Value);
        Assert.Equal(("Paper boat", WorkAudience.Private), (work.Title, work.Audience));
        var release = await api.DbAsync(db => db.WorkReleases.AsNoTracking().SingleAsync());
        Assert.Equal(upload.Fingerprint, release.Fingerprint);
        var folder = api.Services.GetRequiredService<StoragePaths>().Release(release.Id);
        Assert.Equal(["__ayr/source.ayr", "__ayr/work.ayr", "art.png", "cover.png", "index.html"], Directory
            .EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(folder, path)).Order(StringComparer.Ordinal));
        Assert.Equal(file, await File.ReadAllBytesAsync(Path.Combine(folder, ReleasePackages.Source)));
        await using (var download = File.OpenRead(Path.Combine(folder, ReleasePackages.Work)))
        {
            var opened = await AyrFile.OpenAsync(download);
            Assert.Equal(release.Fingerprint, opened.Fingerprint);
            Assert.DoesNotContain(opened.Entries, entry => entry.Name.StartsWith("source/", StringComparison.Ordinal));
        }

        var shown = Assert.Single((await (await api.GetAsync(api.StudioBase(work.Id), WorkMediaApi.Owner)).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray());
        Assert.Equal(("cover", "Ready", "A white circle on black"),
            (shown.GetProperty("kind").GetString(), shown.GetProperty("status").GetString(), shown.GetProperty("altText").GetString()));

        // The same file again is the same version.
        var again = await UploadAndProcessAsync(api, file);
        Assert.Equal(("Ready", upload.WorkId, upload.ReleaseId), (again.Status, again.WorkId, again.ReleaseId));
        Assert.False(Directory.Exists(api.Services.GetRequiredService<StoragePaths>().Release(again.Id)));
        Assert.Equal(1, await api.DbAsync(db => db.WorkMedia.CountAsync()));
    }

    [PostgresFact]
    public async Task A_refused_file_says_what_to_change_and_leaves_nothing()
    {
        await using var api = await WorkMediaApi.StartAsync();

        var upload = await UploadAndProcessAsync(api, CheckedFiles.Work(files: ("keys/server.pem", [1])));

        Assert.Equal(("Failed", PackageRejections.PrivateFile, "keys/server.pem", (Guid?)null, (Guid?)null),
            (upload.Status, upload.ErrorCode, upload.ErrorPlace, upload.WorkId, upload.ReleaseId));
        Assert.StartsWith("“keys/server.pem” has the name of a key", upload.Detail);
        Assert.Equal((0, 0), await api.DbAsync(async db => (await db.Works.CountAsync(), await db.WorkReleases.CountAsync())));
        var paths = api.Services.GetRequiredService<StoragePaths>();
        Assert.False(Directory.Exists(paths.Release(upload.Id)));
        Assert.False(Directory.Exists(paths.Staging(upload.Id)));
    }

    [PostgresFact]
    public async Task A_file_for_a_hidden_work_is_refused_before_it_is_stored()
    {
        await using var api = await WorkMediaApi.StartAsync();
        var work = await api.CreateWorkAsync(WorkAudience.Team, published: false, hidden: true);

        using var response = await UploadAsync(api, CheckedFiles.Work(), work);

        await AssertHiddenAsync(response);
        Assert.False(await api.DbAsync(db => db.WorkUploads.AnyAsync()));
        Assert.False(Directory.Exists(Path.Combine(api.Root, "uploads")) &&
            Directory.EnumerateFiles(Path.Combine(api.Root, "uploads")).Any());
    }

    [PostgresTheory, InlineData(true), InlineData(false)]
    public async Task A_work_that_is_hidden_while_a_file_waits_takes_no_version(bool hidden)
    {
        await using var api = await WorkMediaApi.StartAsync();
        var id = Guid.NewGuid();
        var work = (await UploadAndProcessAsync(api, CheckedFiles.Work(id))).WorkId!.Value;
        using var response = await UploadAsync(api, CheckedFiles.Work(id, "1.1.0"), work);
        if (hidden) await api.DbAsync(db => db.Works.ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow)));
        await ProcessAsync(api);

        var upload = await StatusAsync(api, response.Headers.Location!.OriginalString);

        Assert.Equal(hidden ? ("Failed", PackageRejections.WorkRetired) : ("Ready", null), (upload.Status, upload.ErrorCode));
        Assert.Null((await api.WorkAsync(work)).ActiveReleaseId);
        Assert.Equal(hidden ? 1 : 2, await api.DbAsync(db => db.WorkReleases.CountAsync(r => r.IsValidated)));
    }

    [PostgresTheory, InlineData(true), InlineData(false)]
    public async Task A_version_is_chosen_or_deleted_only_while_the_work_is_not_hidden(bool hidden)
    {
        await using var api = await WorkMediaApi.StartAsync();
        var work = await api.CreateWorkAsync(WorkAudience.Team, published: false, hidden);
        var before = (await api.WorkAsync(work)).ActiveReleaseId;
        var release = TestVersions.Release(work, TestVersions.Says(version: "2.0.0"));
        await api.DbAsync(async db =>
        {
            db.WorkReleases.Add(release);
            await db.SaveChangesAsync();
        });
        var root = $"/api/workspaces/{api.WorkspaceId}/works/{work}";

        using var chosen = await api.SendAsync(HttpMethod.Put, $"{root}/active-release", WorkMediaApi.Owner,
            JsonContent.Create(new { releaseId = release.Id }));
        var active = (await api.WorkAsync(work)).ActiveReleaseId;
        using var deleted = await api.SendAsync(HttpMethod.Delete, $"{root}/releases/{(hidden ? release.Id : before)}", WorkMediaApi.Owner);

        if (hidden)
        {
            await AssertHiddenAsync(chosen);
            await AssertHiddenAsync(deleted);
            Assert.Equal(before, active);
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
            Assert.Equal(release.Id, active);
            Assert.True(deleted.IsSuccessStatusCode, await deleted.Content.ReadAsStringAsync());
        }
        Assert.Equal(hidden ? 2 : 1, await api.DbAsync(db => db.WorkReleases.CountAsync(r => r.IsValidated)));
    }

    private static async Task AssertHiddenAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("title-hidden", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    private static Task<HttpResponseMessage> UploadAsync(WorkMediaApi api, byte[] file, Guid? work = null)
    {
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue(AyrFile.MediaType);
        return api.SendAsync(HttpMethod.Post, $"/api/workspaces/{api.WorkspaceId}/uploads{(work is null ? "" : $"?work={work}")}",
            WorkMediaApi.Owner, content);
    }

    private static async Task<UploadView> UploadAndProcessAsync(WorkMediaApi api, byte[] file)
    {
        using var response = await UploadAsync(api, file);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await ProcessAsync(api);
        return await StatusAsync(api, response.Headers.Location!.OriginalString);
    }

    private static async Task<UploadView> StatusAsync(WorkMediaApi api, string address) =>
        (await (await api.GetAsync(address, WorkMediaApi.Owner)).Content.ReadFromJsonAsync<UploadView>())!;

    /// <summary>Runs the worker until no file and no picture waits.</summary>
    private static async Task ProcessAsync(WorkMediaApi api)
    {
        var worker = ActivatorUtilities.CreateInstance<LocalProcessingWorker>(api.Services);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            while (await api.DbAsync(async db =>
                await db.WorkUploads.AnyAsync(u => u.Status == WorkUploadStatus.Pending || u.Status == WorkUploadStatus.Processing) ||
                await db.WorkMedia.AnyAsync(m => m.Status == WorkMediaStatus.Pending || m.Status == WorkMediaStatus.Processing)))
                await Task.Delay(100, timeout.Token);
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }
}
