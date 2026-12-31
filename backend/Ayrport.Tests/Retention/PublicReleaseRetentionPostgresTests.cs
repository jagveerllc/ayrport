using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;
using static Ayrport.Tests.Retention.RetentionApi;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Retention;

/// <summary>The public catalog gets the same retention protection as other audiences.</summary>
public sealed class PublicReleaseRetentionPostgresTests
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    [PostgresFact]
    public async Task A_public_build_activated_before_the_next_cleanup_is_safe_and_starts_the_old_builds_clock()
    {
        await using var api = await StartAsync(Settings());
        var (work, first, second) = await NewPublicReleaseAsync(api);
        await api.PassAsync();
        api.Clock.Advance(Day * 8);

        using var activate = await ActivateAsync(api, work, second);
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
        Assert.Equal(0, (await api.PassAsync()).InactiveReleases);
        Assert.True(Directory.Exists(api.ReleaseDirectory(second)));
        Assert.Equal(api.Clock.GetUtcNow().AddDays(7), RemoveAt(await NoticeAsync(api, work), first));
        api.Clock.Advance(Day * 7);
        Assert.Equal(1, (await api.PassAsync()).InactiveReleases);
        Assert.False(Directory.Exists(api.ReleaseDirectory(first)));
        Assert.True(Directory.Exists(api.ReleaseDirectory(second)));
    }

    [PostgresFact]
    public async Task An_unused_public_build_expires_as_advertised_and_cannot_replace_the_active_one()
    {
        await using var api = await StartAsync(Settings());
        var (work, first, second) = await NewPublicReleaseAsync(api);
        await api.PassAsync();
        var expires = api.Clock.GetUtcNow().AddDays(7);
        Assert.Equal(expires, RemoveAt(await NoticeAsync(api, work), second));
        api.Clock.Set(expires - TimeSpan.FromMinutes(1));
        Assert.Equal(0, (await api.PassAsync()).InactiveReleases);
        api.Clock.Set(expires);
        Assert.Equal(1, (await api.PassAsync()).InactiveReleases);
        Assert.False(Directory.Exists(api.ReleaseDirectory(second)));
        using var activate = await ActivateAsync(api, work, second);
        Assert.Equal(HttpStatusCode.NotFound, activate.StatusCode);
        Assert.Equal(first, (await api.DbAsync(db => db.Works.SingleAsync(g => g.Id == work))).ActiveReleaseId);
    }

    [PostgresFact]
    public async Task The_newest_build_of_a_title_without_an_active_one_stays()
    {
        await using var api = await StartAsync(Settings());
        var (work, first) = await api.WorkAsync();
        await api.DbAsync(db => db.Works.Where(g => g.Id == work)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.ActiveReleaseId, (Guid?)null).SetProperty(g => g.IsPublished, false)));
        api.Clock.Advance(Day);
        var second = await api.ReleaseAsync(work);
        await api.PassAsync();
        Assert.Equal([first], (await NoticeAsync(api, work)).GetProperty("releases").EnumerateArray()
            .Select(release => release.GetProperty("releaseId").GetGuid()));
        api.Clock.Advance(Day * 30);
        Assert.Equal(1, (await api.PassAsync()).InactiveReleases);
        Assert.Equal(0, (await api.PassAsync()).InactiveReleases);
        Assert.False(Directory.Exists(api.ReleaseDirectory(first)));
        Assert.True(Directory.Exists(api.ReleaseDirectory(second)));
    }

    private static Dictionary<string, string?> Settings() => new() { ["Retention:InactiveReleasesDays"] = "7" };

    private static async Task<(Guid Work, Guid First, Guid Second)> NewPublicReleaseAsync(RetentionApi api)
    {
        var (work, first) = await api.WorkAsync();
        await api.DbAsync(db => db.Works.Where(g => g.Id == work)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.Audience, WorkAudience.Public)));
        return (work, first, await api.ReleaseAsync(work));
    }

    private static Task<HttpResponseMessage> ActivateAsync(RetentionApi api, Guid work, Guid release) =>
        api.SendAsync(HttpMethod.Put, api.Studio(work) + "/active-release", Owner,
            JsonContent.Create(new { releaseId = release }));

    private static async Task<JsonElement> NoticeAsync(RetentionApi api, Guid work)
    {
        using var response = await api.GetAsync(api.Studio(work) + "/retention", Owner);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static DateTimeOffset RemoveAt(JsonElement notice, Guid release) =>
        notice.GetProperty("releases").EnumerateArray()
            .Single(r => r.GetProperty("releaseId").GetGuid() == release).GetProperty("removeAt").GetDateTimeOffset();
}
