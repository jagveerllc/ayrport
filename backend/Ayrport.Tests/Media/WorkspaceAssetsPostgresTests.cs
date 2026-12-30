using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Api;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Ayrport.Tests.Media.GameMediaApi;

namespace Ayrport.Tests.Media;

public sealed class WorkspaceAssetsPostgresTests
{
    private static string PathFor(GameMediaApi api) => $"/api/workspaces/{api.WorkspaceId}/assets";

    private static AssetUpload Project(byte[] data, Guid? previousId = null, params Guid[] pins) =>
        new("Star chart", "By the team", "graphics", "application/json", data.Length,
            Convert.ToHexStringLower(SHA256.HashData(data)), ["Space", "Sky"], pins, previousId);

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }
    }

    private static Task<HttpResponseMessage> Reserve(GameMediaApi api, AssetUpload upload, string? workspace = null) =>
        api.SendAsync(HttpMethod.Post, $"/api/workspaces/{workspace ?? api.WorkspaceId}/assets",
            Owner, JsonContent.Create(upload));

    private static async Task<Guid> Begin(GameMediaApi api, AssetUpload upload) =>
        (await Read<AssetReservation>(await Reserve(api, upload))).Id;

    private static Task<HttpResponseMessage> Send(GameMediaApi api, Guid id, byte[] bytes, string subject = Owner) =>
        api.SendAsync(HttpMethod.Put, $"{PathFor(api)}/{id}", subject, new ByteArrayContent(bytes));

    private static async Task<AssetVersion> Save(GameMediaApi api, AssetUpload upload, byte[] bytes) =>
        await Read<AssetVersion>(await Send(api, await Begin(api, upload), bytes));

    private static Task<HttpResponseMessage> Delete(GameMediaApi api, AssetVersion asset) =>
        api.SendAsync(HttpMethod.Delete, $"{PathFor(api)}/{asset.AssetId}?revision={asset.Id}", Owner);

    private static Task<long> Usage(GameMediaApi api) =>
        api.DbAsync(db => RetainedStorage.UsedBytesAsync(db, api.WorkspaceId, default));

    private static Task<int> Sweep(GameMediaApi api) =>
        api.Services.GetRequiredService<DraftFileCleanup>().SweepAsync(default);

    [PostgresFact]
    public async Task Private_versions_pin_their_inputs_and_only_one_competing_replacement_can_win()
    {
        await using var api = await StartAsync(studioMedia: true);
        var picture = TestImages.Png(64, 64);
        var original = await Save(api, Project(picture) with { Kind = "image", ContentType = "image/png" }, picture);
        var one = "{\"title\":1}"u8.ToArray();
        var first = await Save(api, Project(one, null, original.Id), one);
        var two = "{\"title\":2}"u8.ToArray();
        var replacement = Project(two, first.Id);
        var ids = await Task.WhenAll(Begin(api, replacement), Begin(api, replacement));
        Assert.Equal(picture.Length + one.Length + two.Length, await Usage(api));
        var responses = await Task.WhenAll(ids.Select(id => Send(api, id, two)));
        var second = await Read<AssetVersion>(Assert.Single(responses, r => r.IsSuccessStatusCode));
        Assert.Equal(HttpStatusCode.Conflict, Assert.Single(responses, r => !r.IsSuccessStatusCode).StatusCode);
        Assert.Equal((first.AssetId, 2), (second.AssetId, second.Version));
        Assert.Equal(HttpStatusCode.Conflict, (await Reserve(api, replacement)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Delete(api, first)).StatusCode);

        var list = await Read<AssetVersion[]>(await api.GetAsync(PathFor(api), Owner));
        Assert.Equal(3, list.Length);
        var source = list.Single(a => a.Id == original.Id);
        Assert.Equal(first.Id, Assert.Single(source.UsedBy));
        Assert.Equal("By the team", source.Rights);
        Assert.Equal(["Space", "Sky"], source.Tags);
        Assert.Empty(second.Dependencies);
        Assert.Equal(HttpStatusCode.Conflict, (await Delete(api, original)).StatusCode);

        using var read = await api.GetAsync($"{PathFor(api)}/{first.Id}", Owner);
        Assert.Equal(one, await read.Content.ReadAsByteArrayAsync());
        Assert.True(read.Headers.CacheControl!.NoStore);
        Assert.Equal("attachment", read.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("application/octet-stream", read.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NoContent, (await Delete(api, second)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Delete(api, original)).StatusCode);
        Assert.Equal(picture.Length + one.Length + two.Length, await Usage(api));
        Assert.Equal(3, await Sweep(api));
        Assert.Equal(0, await Usage(api));
    }

    [PostgresFact]
    public async Task Editors_cannot_reference_foreign_versions_and_revoked_members_cannot_finish_uploads()
    {
        await using var api = await StartAsync(studioMedia: true);
        var data = "{}"u8.ToArray();
        var source = await Save(api, Project(data), data);
        var other = api.Accounts.Team("other", Owner);
        Assert.Equal(HttpStatusCode.NotFound, (await Reserve(api, Project(data, source.Id), other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Reserve(api, Project(data, null, source.Id), other)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"/api/workspaces/{other}/assets/{source.Id}", Owner)).StatusCode);
        foreach (var caller in new[] { Viewer, Stranger })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(PathFor(api), caller)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"{PathFor(api)}/{source.Id}", caller)).StatusCode);
        }
        var pending = await Begin(api, Project(data));
        api.Accounts.Join(api.WorkspaceId, Owner, WorkspaceRole.Viewer);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(api, pending, data)).StatusCode);
        await api.DbAsync(async db =>
        {
            Assert.Contains(api.WorkspaceId, await GameTakedown.WorkspacesAsync(db, null, 100, default));
            await GameTakedown.EraseWorkspaceAsync(db, api.WorkspaceId, DateTimeOffset.UtcNow, default);
            Assert.Empty(await db.WorkspaceAssets.ToListAsync());
        });
        Assert.Equal(1, await Sweep(api));
        Assert.Equal(0, await Usage(api));
    }

    [PostgresFact]
    public async Task Reservations_share_one_quota_charge_and_abandoned_or_invalid_uploads_are_pruned()
    {
        await using var api = await StartAsync(studioMedia: true);
        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["retained_bytes_mb"] = 1 });
        var data = Encoding.UTF8.GetBytes("{}".PadRight(1024 * 1024));
        var id = await Begin(api, Project(data));
        var duplicate = await Begin(api, Project(data));
        Assert.Equal(HttpStatusCode.PaymentRequired, (await Reserve(api, Project("{}"u8.ToArray()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync($"{PathFor(api)}/{id}", Owner)).StatusCode);
        var a = await Read<AssetVersion>(await Send(api, id, data));
        var b = await Read<AssetVersion>(await Send(api, duplicate, data));
        Assert.Equal(data.Length, await Usage(api));
        Assert.Equal(HttpStatusCode.NoContent, (await Delete(api, a)).StatusCode);
        Assert.Equal(0, await Sweep(api));
        Assert.Equal(HttpStatusCode.NoContent, (await Delete(api, b)).StatusCode);
        Assert.Equal(1, await Sweep(api));

        await Begin(api, Project(data));
        await api.DbAsync(db => db.WorkspaceAssets.ExecuteUpdateAsync(set =>
            set.SetProperty(v => v.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        Assert.Equal(1, await Sweep(api));
        foreach (var bytes in new[] { "[]"u8.ToArray(), "{x"u8.ToArray() })
        {
            var rejected = await Send(api, await Begin(api, Project(bytes)), bytes);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
        Assert.Equal(2, await Sweep(api));
        Assert.Equal(0, await Usage(api));
    }

    [PostgresFact]
    public async Task An_interrupted_orphan_sweep_cannot_revive_an_asset_without_bytes()
    {
        await using var api = await StartAsync(studioMedia: true);
        var data = "{}"u8.ToArray();
        var version = await Save(api, Project(data), data);
        Assert.Equal(HttpStatusCode.NoContent, (await Delete(api, version)).StatusCode);
        // Simulate a crash between deleting the object and committing removal of its quota row.
        var blob = await api.DbAsync(db => db.WorkspaceBlobs.Select(b => b.Id).SingleAsync());
        await api.Services.GetRequiredService<IDraftFiles>().DeleteAsync(blob);
        var replacement = await Save(api, Project(data), data);
        Assert.Equal(data.Length, await Usage(api));
        using var read = await api.GetAsync($"{PathFor(api)}/{replacement.Id}", Owner);
        Assert.Equal(data, await read.Content.ReadAsByteArrayAsync());
    }

    [PostgresFact]
    public async Task Title_placements_are_private_pinned_and_detach_one_copy_at_a_time()
    {
        await using var api = await StartAsync(native: true, studioMedia: true);
        var games = $"/api/workspaces/{api.WorkspaceId}/games";
        var title = new { title = "Stars", slug = "stars", kind = "image", description = "Night sky" };
        var game = (await Read<JsonElement>(await api.SendAsync(HttpMethod.Post, games, Owner, JsonContent.Create(title))))
            .GetProperty("id").GetGuid();
        var studio = $"{games}/{game}";
        var path = api.StudioBase(game);
        var png = TestImages.Png(640, 360);
        var source = await Save(api, Project(png) with { Kind = "image", ContentType = "image/png" }, png);
        async Task<HttpResponseMessage> Place(Guid origin)
        {
            using var form = Form(png, "illustration", "A star");
            form.Add(new StringContent($"{origin},{origin}"), "assetVersionIds");
            return await api.SendAsync(HttpMethod.Post, path, Owner, form);
        }
        async Task<AssetTitleUse[]> Uses() =>
            (await Read<AssetVersion[]>(await api.GetAsync(PathFor(api), Owner))).Single(v => v.Id == source.Id).TitleUses;

        var other = api.Accounts.Team("other", Owner);
        var foreign = await Read<AssetReservation>(await Reserve(api, Project("{}"u8.ToArray()), other));
        using var uploaded = await api.SendAsync(HttpMethod.Put, $"/api/workspaces/{other}/assets/{foreign.Id}",
            Owner, new ByteArrayContent("{}"u8.ToArray()));
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Place(foreign.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Place(await Begin(api, Project("{}"u8.ToArray())))).StatusCode);

        var first = (await Read<JsonElement>(await Place(source.Id))).GetProperty("id").GetGuid();
        var second = (await Read<JsonElement>(await Place(source.Id))).GetProperty("id").GetGuid();
        Assert.Equal(2, await api.ProcessAllAsync());
        Assert.Equal(2, (await Uses()).Length);
        Assert.Equal(HttpStatusCode.Conflict, (await Delete(api, source)).StatusCode);
        using var listing = await api.GetAsync(path, Owner);
        Assert.DoesNotContain(source.Id.ToString(), await listing.Content.ReadAsStringAsync());

        var release = (await Read<JsonElement>(await api.SendAsync(HttpMethod.Post, $"{studio}/editions", Owner,
            JsonContent.Create(new { mediaIds = new[] { first } })))).GetProperty("releaseId").GetGuid();
        using var edition = await api.GetAsync($"{studio}/editions/{release}/export", Owner);
        Assert.Equal(HttpStatusCode.OK, edition.StatusCode);
        Assert.DoesNotContain(source.Id.ToString(), await edition.Content.ReadAsStringAsync());
        var content = new { edition = new { mediaIds = new[] { second } } };
        var revision = (await Read<JsonElement>(await api.SendAsync(HttpMethod.Put, $"{studio}/draft", Owner,
            JsonContent.Create(new { content })))).GetProperty("revision").GetGuid();
        var uses = await Uses();
        Assert.Equal(release, Assert.Single(uses.Single(u => u.MediaId == first).ReleaseIds));
        Assert.True(uses.Single(u => u.MediaId == second).Draft);
        foreach (var id in new[] { first, second })
            Assert.Equal(HttpStatusCode.Conflict, (await api.SendAsync(HttpMethod.Delete, $"{path}/{id}", Owner)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await api.SendAsync(HttpMethod.Delete, $"{studio}/draft?revision={revision}", Owner)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await api.SendAsync(HttpMethod.Delete, $"{path}/{second}", Owner)).StatusCode);
        Assert.Equal(first, Assert.Single(await Uses()).MediaId);
        Assert.Equal(HttpStatusCode.Conflict, (await Delete(api, source)).StatusCode);
    }

    [AudioPublicationTests.AudioFact(database: true)]
    public async Task Track_sources_are_private_and_pinned_during_processing_in_drafts_and_in_retained_releases()
    {
        await using var api = await StartAsync(track: true, studioMedia: true);
        var games = $"/api/workspaces/{api.WorkspaceId}/games";
        var title = new { title = "Waves", slug = "waves", kind = "track", description = "Field recordings" };
        var game = (await Read<JsonElement>(await api.SendAsync(HttpMethod.Post, games, Owner, JsonContent.Create(title))))
            .GetProperty("id").GetGuid();
        var studio = $"{games}/{game}";
        var wav = AudioPublicationTests.Tone();
        var source = await Save(api, Project(wav) with { Kind = "audio", ContentType = "audio/wav" }, wav);
        var data = "{}"u8.ToArray();
        var project = await Save(api, Project(data) with { Kind = "sound" }, data);
        var picture = await Save(api, Project(data), data);
        async Task<HttpResponseMessage> Place(string ids, string actor = Owner)
        {
            using var content = new ByteArrayContent(wav);
            content.Headers.ContentType = new("audio/wav");
            return await api.SendAsync(HttpMethod.Post, $"{studio}/audio", actor, content,
                request => request.Headers.Add("X-Ayrport-Asset-Versions", ids));
        }
        async Task<AssetTitleUse[]> Uses() =>
            (await Read<AssetVersion[]>(await api.GetAsync(PathFor(api), Owner))).Single(v => v.Id == source.Id).TitleUses;

        Assert.Equal(HttpStatusCode.BadRequest, (await Place("invalid")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Place(source.Id.ToString(), Viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Place($"{source.Id},{picture.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Place(Guid.NewGuid().ToString())).StatusCode);
        var master = await Read<UploadedTrack>(await Place($"{source.Id},{project.Id},{source.Id}"));
        Assert.Equal(master.Id, Assert.Single(await Uses()).MediaId);
        Assert.Equal(HttpStatusCode.Conflict, (await Delete(api, source)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Delete(api, project)).StatusCode);
        using var processor = ActivatorUtilities.CreateInstance<AudioProcessing>(api.Services);
        await processor.ProcessAsync(master.Id, default);
        var edition = new { audioId = master.Id };
        await Read<JsonElement>(await api.SendAsync(HttpMethod.Put, $"{studio}/draft", Owner,
            JsonContent.Create(new { content = new { edition } })));
        Assert.True(Assert.Single(await Uses()).Draft);
        var release = (await Read<JsonElement>(await api.SendAsync(HttpMethod.Post, $"{studio}/editions", Owner,
            JsonContent.Create(edition)))).GetProperty("releaseId").GetGuid();
        using var export = await api.GetAsync($"{studio}/editions/{release}/export", Owner);
        export.EnsureSuccessStatusCode();
        Assert.DoesNotContain(source.Id.ToString(), await export.Content.ReadAsStringAsync());

        var unused = await Read<UploadedTrack>(await Place(source.Id.ToString()));
        await processor.ProcessAsync(unused.Id, default);
        Assert.Equal(2, (await Uses()).Length);
        await api.DbAsync(db => processor.SweepAsync(db, DateTimeOffset.UtcNow.AddDays(2), default));
        var retained = Assert.Single(await Uses());
        Assert.Equal(master.Id, retained.MediaId);
        Assert.Equal(release, Assert.Single(retained.ReleaseIds));
        Assert.False(await api.DbAsync(db => db.Set<AudioAssetOrigin>().AnyAsync(o => o.AudioId == unused.Id)));
    }

    [PostgresFact]
    public async Task Story_pictures_pin_private_sources_until_the_last_scene_releases_them()
    {
        await using var api = await StartAsync(studioMedia: true);
        var game = await api.CreateGameAsync(GameAudience.Team, published: false, story: true);
        var draft = $"/api/workspaces/{api.WorkspaceId}/games/{game}/draft";
        var original = TestImages.Png(640, 360);
        var upload = Project(original) with { Kind = "image", ContentType = "image/png" };
        var source = await Save(api, upload, original);
        var data = "{}"u8.ToArray();
        var project = await Save(api, Project(data), data);
        var sound = await Save(api, Project(data) with { Kind = "sound" }, data);
        var other = api.Accounts.Team("other", Owner);
        var foreign = await Read<AssetReservation>(await Reserve(api, upload, other));
        await Read<AssetVersion>(await api.SendAsync(HttpMethod.Put, $"/api/workspaces/{other}/assets/{foreign.Id}",
            Owner, new ByteArrayContent(original)));

        var rendered = TestImages.Png(320, 180);
        var hash = Convert.ToHexStringLower(SHA256.HashData(rendered));
        Assert.NotEqual(source.Sha256, hash);
        const string path = "art/stars.png";
        var files = new Dictionary<string, string> { [path] = hash, ["art/../stars.png"] = hash };
        Task<HttpResponseMessage> SaveScenes(object[] scenes, Guid? revision = null, bool retain = true) =>
            api.SendAsync(HttpMethod.Put, draft, Owner, JsonContent.Create(new
            {
                content = new { story = new { scenes }, files },
                revision, files = retain ? new[] { hash } : Array.Empty<string>()
            }));
        async Task<AssetTitleUse[]> Uses(AssetVersion asset) =>
            (await Read<AssetVersion[]>(await api.GetAsync(PathFor(api), Owner))).Single(v => v.Id == asset.Id).TitleUses;

        var first = new { id = "first", image = path, artSources = new[] { source.Id, project.Id, source.Id } };
        var second = new { id = "second", image = path, artSources = new[] { source.Id } };
        Assert.Equal(HttpStatusCode.Conflict, (await SaveScenes([first])).StatusCode);
        using var file = await api.SendAsync(HttpMethod.Put, $"{draft}/files/{hash}", Owner, new ByteArrayContent(rendered));
        file.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await SaveScenes([first], retain: false)).StatusCode);
        foreach (var invalid in new object[]
        {
            new { first.artSources }, new { image = "art/missing.png", first.artSources },
            new { image = "art/../stars.png", first.artSources }, new { image = path, artSources = source.Id },
            new { image = path, artSources = new[] { "invalid" } },
            new { image = path, artSources = Enumerable.Repeat(source.Id, 257) },
            new { image = path, artSources = new[] { source.Id, sound.Id } },
            new { image = path, artSources = new[] { foreign.Id } },
            new { image = path, artSources = new[] { await Begin(api, upload) } }
        })
            Assert.Equal(HttpStatusCode.Conflict, (await SaveScenes([invalid])).StatusCode);

        var attached = await Read<SavedDraft>(await SaveScenes([first, second]));
        var uses = await Uses(source);
        Assert.Equal(2, uses.Length);
        Assert.All(uses, use =>
        {
            Assert.Equal((game, true, false), (use.GameId, use.Draft, use.Live));
            Assert.Equal(attached.Revision, use.DraftRevision);
            Assert.Empty(use.ReleaseIds);
        });
        Assert.Equal(uses[0].MediaId, Assert.Single(await Uses(project)).MediaId);
        var newer = await Save(api, upload with { PreviousId = source.Id }, original);
        Assert.Empty(await Uses(newer));
        Assert.Equal(HttpStatusCode.Conflict, (await Delete(api, project)).StatusCode);
        var remaining = await Read<SavedDraft>(await SaveScenes([second], attached.Revision));
        Assert.Equal(remaining.Revision, Assert.Single(await Uses(source)).DraftRevision);
        Assert.Equal(HttpStatusCode.NoContent, (await Delete(api, project)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Delete(api, newer)).StatusCode);
        var detached = await Read<SavedDraft>(await SaveScenes([new { image = path, description = source.Id }], remaining.Revision));
        Assert.Empty(await Uses(source));
        Assert.Equal(HttpStatusCode.NoContent, (await Delete(api, newer)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SaveScenes([second], detached.Revision)).StatusCode);
    }

    [PostgresFact]
    public async Task Story_takes_pin_only_matching_private_audio_until_the_current_draft_detaches_them()
    {
        await using var api = await StartAsync(studioMedia: true);
        var game = await api.CreateGameAsync(GameAudience.Team, published: false, story: true);
        var draft = $"/api/workspaces/{api.WorkspaceId}/games/{game}/draft";
        var wav = AudioPublicationTests.Tone();
        var upload = Project(wav) with { Kind = "audio", ContentType = "audio/wav" };
        var source = await Save(api, upload, wav);
        var other = api.Accounts.Team("other", Owner);
        var foreign = await Read<AssetReservation>(await Reserve(api, upload, other));
        await Read<AssetVersion>(await api.SendAsync(HttpMethod.Put, $"/api/workspaces/{other}/assets/{foreign.Id}",
            Owner, new ByteArrayContent(wav)));
        var id = Guid.NewGuid();
        var path = $"takes/{id:D}.bin";
        var files = new Dictionary<string, string> { [path] = source.Sha256 };
        using var file = await api.SendAsync(HttpMethod.Put, $"{draft}/files/{source.Sha256}", Owner, new ByteArrayContent(wav));
        file.EnsureSuccessStatusCode();
        Task<HttpResponseMessage> SaveScene(object[] takes, Guid? revision = null) =>
            api.SendAsync(HttpMethod.Put, draft, Owner, JsonContent.Create(new
            {
                content = new
                {
                    story = new { scenes = new[] { new { text = source.Id.ToString(), narration = new { takes } } } },
                    files
                },
                revision, files = new[] { source.Sha256 }
            }));
        async Task<AssetTitleUse[]> Uses() =>
            (await Read<AssetVersion[]>(await api.GetAsync(PathFor(api), Owner))).Single(v => v.Id == source.Id).TitleUses;

        Assert.Equal(HttpStatusCode.Conflict, (await SaveScene([new { path, versionId = foreign.Id }])).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SaveScene([new { path, versionId = 1 }])).StatusCode);
        var another = AudioPublicationTests.Tone(2);
        var mismatch = await Save(api, Project(another) with { Kind = "audio", ContentType = "audio/wav" }, another);
        Assert.Equal(HttpStatusCode.Conflict, (await SaveScene([new { path, versionId = mismatch.Id }])).StatusCode);

        var take = new { path, versionId = source.Id };
        var attached = await Read<SavedDraft>(await SaveScene([take]));
        var use = Assert.Single(await Uses());
        Assert.Equal((game, id, true, false), (use.GameId, use.MediaId, use.Draft, use.Live));
        Assert.Equal(attached.Revision, use.DraftRevision);
        Assert.Empty(use.ReleaseIds);
        var newer = await Save(api, upload with { PreviousId = source.Id }, wav);
        Assert.Equal(HttpStatusCode.Conflict, (await SaveScene([], Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Delete(api, newer)).StatusCode);
        var detached = await Read<SavedDraft>(await SaveScene([new { path, transcript = source.Id }], attached.Revision));
        Assert.Empty(await Uses());
        Assert.Equal(HttpStatusCode.Conflict, (await Delete(api, source)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Delete(api, newer)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SaveScene([take], detached.Revision)).StatusCode);
    }

    [PostgresFact]
    public async Task Disabled_creation_refuses_new_reservations()
    {
        await using var api = await StartAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await Reserve(api, Project("{}"u8.ToArray()))).StatusCode);
        Assert.Equal(0, await Usage(api));
    }
}
