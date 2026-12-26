using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Media;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using static Ayrport.Tests.Media.GameMediaApi;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Media;

/// <summary>
/// <c>retained_bytes_mb</c> counts what storage holds for a workspace: release files and image renditions alike, in
/// the package and image commits, the usage the studio shows, and until a deleted item's files are gone.
/// </summary>
public sealed class RetainedQuotaPostgresTests
{
    [PostgresTheory]
    [InlineData(1)]
    [InlineData(20480)]
    [InlineData(40960)]
    public async Task Images_and_releases_share_the_retained_limit_up_to_the_exact_byte(int limitMiB)
    {
        var limit = limitMiB * 1024L * 1024;
        await using var api = await StartAsync();
        var game = await api.CreateGameAsync(GameAudience.Team, published: false);
        var first = await api.ReadyImageAsync(game);
        var image = await RenditionBytesAsync(api, first);
        Assert.True(image > 0);

        // The workspace holds exactly its limit: one release file and the image's renditions.
        await api.DbAsync(async db =>
        {
            var release = (await db.Games.AsNoTracking().SingleAsync(g => g.Id == game)).ActiveReleaseId!.Value;
            db.ReleaseFiles.Add(new ReleaseFileRecord
            {
                ReleaseId = release, Path = "index.html", Bytes = limit - image, Sha256 = new string('a', 64)
            });
            await db.SaveChangesAsync();
        });
        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["retained_bytes_mb"] = limitMiB });
        Assert.Equal(limit, await UsageAsync(api));
        // A package commit sees the image bytes: not one byte more fits.
        await api.DbAsync(db => RetainedStorageQuota.EnsureFitsAsync(db, api.WorkspaceId, 0, limitMiB, CancellationToken.None));
        await api.DbAsync(db => Assert.ThrowsAsync<RetainedQuotaExceededException>(() =>
            RetainedStorageQuota.EnsureFitsAsync(db, api.WorkspaceId, 1, limitMiB, CancellationToken.None)));

        // An image commit sees the release bytes: the same image again doesn't fit, and leaves nothing behind.
        var refused = await UploadAsync(api, game);
        await api.ProcessAllAsync();
        var failed = await StudioAsync(api, game, refused);
        Assert.Equal((GameMediaStatus.Failed, "retained-quota-exceeded"), (failed.Status, failed.ErrorCode));
        Assert.False(Directory.Exists(Path.Combine(api.Root, "media", refused.ToString("N"))));
        Assert.Equal(0L, await RenditionBytesAsync(api, refused));
        Assert.Equal(limit, await UsageAsync(api));

        // A deleted image counts until its files are gone, then frees exactly its bytes.
        using (var delete = await api.SendAsync(HttpMethod.Delete, $"{api.StudioBase(game)}/{first}", Owner))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(limit, await UsageAsync(api));
        Assert.Equal(1, await api.SweepAsync());
        Assert.Equal(limit - image, await UsageAsync(api));
        await api.DbAsync(db => Assert.ThrowsAsync<RetainedQuotaExceededException>(() =>
            RetainedStorageQuota.EnsureFitsAsync(db, api.WorkspaceId, image + 1, limitMiB, CancellationToken.None)));

        // The same image fits again, filling the limit exactly: equal to the limit is allowed.
        var again = await UploadAsync(api, game);
        await api.ProcessAllAsync();
        Assert.Equal(GameMediaStatus.Ready, (await StudioAsync(api, game, again)).Status);
        Assert.Equal(image, await RenditionBytesAsync(api, again));
        Assert.Equal(limit, await UsageAsync(api));
    }

    private static async Task<Guid> UploadAsync(GameMediaApi api, Guid game)
    {
        using var response = await api.UploadAsync(game, TestImages.Png(1280, 720), caption: "Lift off");
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StudioMediaView>(Json))!.Id;
    }

    private static async Task<StudioMediaView> StudioAsync(GameMediaApi api, Guid game, Guid media)
    {
        using var response = await api.GetAsync($"{api.StudioBase(game)}/{media}", Owner);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<StudioMediaView>(Json))!;
    }

    private static Task<long> RenditionBytesAsync(GameMediaApi api, Guid media) => api.DbAsync(db =>
        db.GameMediaRenditions.Where(r => r.MediaId == media).SumAsync(r => r.Bytes));

    private static async Task<long> UsageAsync(GameMediaApi api)
    {
        using var response = await api.GetAsync($"/api/workspaces/{api.WorkspaceId}/usage", Owner);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var usage = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return usage.RootElement.GetProperty("retainedBytes").GetInt64();
    }
}
