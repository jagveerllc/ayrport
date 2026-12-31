using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Format;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Access;

/// <summary>
/// A work's file to keep: for players the active version without its source, where the maker allows that and it isn't for sale, and for
/// the title's editors every version as it was uploaded. Its address is all that it takes, for ten minutes.
/// </summary>
public sealed class DownloadsPostgresTests
{
    private const string Work = "the packed work", Source = "the packed work and its source";

    [PostgresFact]
    public async Task A_player_keeps_the_active_version_without_its_source_when_its_maker_allows_it()
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var workspace = hosts.Publisher();
        var work = await SeedAsync(hosts, db, workspace, allowed: false);
        var host = hosts.People.Host("player");
        var (player, guest) = (host.CreateClient(), hosts.People.Anonymous());

        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(player, work)).StatusCode);
        Assert.False(await MayKeepAsync(player, work));
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.Download, true));
        Assert.True(await MayKeepAsync(player, work));
        Assert.True(await MayKeepAsync(guest, work));

        var file = await PrepareAsync(player, work);
        Assert.Equal(($"game-{work:N}-1.0.0.ayr", Work.Length), (file.Name, file.Bytes));
        Assert.InRange(file.ExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10));
        var token = file.Address.Split('/')[^1];
        Assert.Equal(SecretTokens.Hash(token), (await db.WorkDownloads.SingleAsync()).TokenHash);

        // The browser that saves it sends no sign-in. It never becomes a page of this origin.
        using (var whole = await SendAsync(player, file.Address))
        {
            Assert.Equal(Work, await whole.Content.ReadAsStringAsync());
            Assert.Equal(AyrFile.MediaType, whole.Content.Headers.ContentType?.MediaType);
            Assert.Equal($"attachment; filename=\"{file.Name}\"", whole.Content.Headers.ContentDisposition?.ToString());
            Assert.Equal("nosniff", Assert.Single(whole.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal("sandbox; default-src 'none'", Assert.Single(whole.Headers.GetValues("Content-Security-Policy")));
            Assert.Equal("same-origin", Assert.Single(whole.Headers.GetValues("Cross-Origin-Resource-Policy")));
            Assert.True(whole.Headers.CacheControl is { NoStore: true, Private: true });
        }
        Assert.Equal(Work.Length, await host.Services.SentAsync(db, workspace));

        using var head = await SendAsync(player, file.Address, method: HttpMethod.Head);
        Assert.Equal((HttpStatusCode.OK, Work.Length), (head.StatusCode, head.Content.Headers.ContentLength));
        using var part = await SendAsync(player, file.Address, new(4, 9));
        Assert.Equal((HttpStatusCode.PartialContent, "packed"), (part.StatusCode, await part.Content.ReadAsStringAsync()));
        Assert.Equal($"bytes 4-9/{Work.Length}", part.Content.Headers.ContentRange?.ToString());
        using var beyond = await SendAsync(player, file.Address, new(Work.Length, null));
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, beyond.StatusCode);
        // Only what was sent counts.
        Assert.Equal(Work.Length + "packed".Length, await host.Services.SentAsync(db, workspace));

        Assert.Equal(Work, await guest.GetStringAsync(file.Address));
        foreach (var nothing in new[]
        {
            $"/api/downloads/{token[..^1]}", $"https://shared.games.example.test{file.Address}",
            $"https://g-l{Guid.NewGuid():N}.games.example.test{file.Address}"
        })
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(nothing)).StatusCode);
    }

    public enum End
    {
        NotAllowed, ForSale, Hidden, Unpublished, AudienceChanged, PlanEnded, VersionDeleted, LeftTeam, AccountsSilent, TimeIsUp
    }

    [PostgresTheory]
    [InlineData(End.NotAllowed)]
    [InlineData(End.ForSale)]
    [InlineData(End.Hidden)]
    [InlineData(End.Unpublished)]
    [InlineData(End.AudienceChanged)]
    [InlineData(End.PlanEnded)]
    [InlineData(End.VersionDeleted)]
    [InlineData(End.LeftTeam)]
    [InlineData(End.AccountsSilent)]
    [InlineData(End.TimeIsUp)]
    public async Task The_address_of_a_file_ends_with_the_right_to_keep_it(End end)
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var team = hosts.Accounts.Team("studio", "publisher", ("player", WorkspaceRole.Viewer));
        hosts.Accounts.Publish(team);
        var work = await SeedAsync(hosts, db, team, end is End.LeftTeam or End.AccountsSilent ? WorkAudience.Team : WorkAudience.Public);
        if (end is End.AudienceChanged) hosts.Accounts.Leave(team, "player");
        var player = hosts.People.As("player");
        var file = await PrepareAsync(player, work);
        Assert.Equal(Work, await player.GetStringAsync(file.Address));

        await (end switch
        {
            End.NotAllowed => db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.Download, false)),
            End.ForSale => db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.CreatorSale, true)
                .SetProperty(w => w.CreatorProduct, "ayrport").SetProperty(w => w.CreatorPrice, 500)),
            End.Hidden => db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.HiddenAt, DateTimeOffset.UtcNow)),
            End.Unpublished => db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.IsPublished, false)),
            End.AudienceChanged => db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.Audience, WorkAudience.Team)),
            End.VersionDeleted => db.WorkReleases.ExecuteUpdateAsync(set => set.SetProperty(r => r.IsValidated, false)),
            End.TimeIsUp => db.WorkDownloads.ExecuteUpdateAsync(set => set.SetProperty(d => d.ExpiresAt, DateTimeOffset.UtcNow)),
            _ => Task.CompletedTask
        });
        if (end == End.LeftTeam) hosts.Accounts.Leave(team, "player");
        if (end == End.PlanEnded) hosts.Accounts.Publish(team, paidThrough: DateTimeOffset.UtcNow);
        hosts.Accounts.Down = end == End.AccountsSilent;

        var refused = end == End.AccountsSilent ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NotFound;
        using var gone = await player.GetAsync(file.Address);
        Assert.Equal(refused, gone.StatusCode);
        Assert.DoesNotContain(Work, await gone.Content.ReadAsStringAsync());
        Assert.Equal(end == End.TimeIsUp ? HttpStatusCode.OK : refused, (await AskAsync(player, work)).StatusCode);
        // Nor does its maker get a title for sale from its page.
        if (end == End.ForSale) Assert.Equal(refused, (await AskAsync(hosts.People.As("publisher"), work)).StatusCode);
    }

    [PostgresFact]
    public async Task Editors_keep_every_version_as_it_was_uploaded_also_after_a_lapse_and_while_the_title_is_hidden()
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var team = hosts.Accounts.Team("studio", "publisher", ("editor", WorkspaceRole.Member), ("viewer", WorkspaceRole.Viewer));
        hosts.Accounts.Publish(team);
        var work = await SeedAsync(hosts, db, team, allowed: false);
        var active = await db.WorkReleases.Select(r => r.Id).SingleAsync();
        var (later, removed) = (TestVersions.Release(work, TestVersions.Says(version: "1.1.0")),
            TestVersions.Release(work, TestVersions.Says(version: "0.9.0")));
        removed.IsValidated = false;
        db.WorkReleases.AddRange(later, removed);
        await KeepAsync(hosts, db, later.Id, source: false);
        var editor = hosts.People.As("editor");

        var file = await PrepareAsync(editor, work, Studio(team, work, active));
        Assert.Equal(($"game-{work:N}-1.0.0.ayr", Source.Length), (file.Name, file.Bytes));
        Assert.Equal(Source, await editor.GetStringAsync(file.Address));
        // One that has no source part is the file that players get.
        Assert.Equal(Work, await editor.GetStringAsync((await PrepareAsync(editor, work, Studio(team, work, later.Id))).Address));

        hosts.Accounts.Publish(team, paidThrough: DateTimeOffset.UtcNow);
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.HiddenAt, DateTimeOffset.UtcNow)
            .SetProperty(w => w.CreatorSale, true)
            .SetProperty(w => w.CreatorProduct, "ayrport").SetProperty(w => w.CreatorPrice, 500));
        file = await PrepareAsync(editor, work, Studio(team, work, active));
        Assert.Equal(Source, await editor.GetStringAsync(file.Address));

        foreach (var nobody in new[] { "viewer", "stranger" })
            Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(hosts.People.As(nobody), work, Studio(team, work, active))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(hosts.People.Anonymous(), work, Studio(team, work, active))).StatusCode);
        foreach (var nothing in new[]
        {
            Studio(hosts.Accounts.Personal("editor"), work, active), Studio(team, work, removed.Id), Studio(team, work, Guid.NewGuid()),
            Studio(team, Guid.NewGuid(), active)
        })
            Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(editor, work, nothing)).StatusCode);
        await using (var host = new AyrportApiFactory(hosts.Settings(hosts.People.ConnectionString)) { Accounts = hosts.Accounts })
        using (var script = host.ClientFor(await TestKeys.MakeAsync(hosts.People.As("publisher"), team)))
            Assert.Contains((await AskAsync(script, work, Studio(team, work, active))).StatusCode,
                new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden });

        // It ends with the person's place in the Team, and for everyone with the title.
        hosts.Accounts.Leave(team, "editor");
        Assert.Equal(HttpStatusCode.NotFound, (await editor.GetAsync(file.Address)).StatusCode);
        var owner = hosts.People.As("publisher");
        file = await PrepareAsync(owner, work, Studio(team, work, active));
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.RetiredAt, DateTimeOffset.UtcNow));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(file.Address)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(owner, work, Studio(team, work, active))).StatusCode);
    }

    [PostgresFact]
    public async Task Files_to_keep_take_from_the_workspaces_downloads_of_the_month_and_end_with_them()
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var workspace = hosts.Publisher(limits: new() { ["monthly_delivery_mb"] = 1 });
        var work = await SeedAsync(hosts, db, workspace);
        db.Downloads.Add(TestDownloads.Of(workspace, 1024 * 1024 - Work.Length - 1, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var player = hosts.People.As("player");

        var file = await PrepareAsync(player, work);
        Assert.Equal(Work, await player.GetStringAsync(file.Address));
        await TeamPeople.AssertProblemAsync(await player.GetAsync(file.Address), HttpStatusCode.TooManyRequests, "download-limit");
        await db.Downloads.ExecuteUpdateAsync(set => set.SetProperty(d => d.Bytes, 1024 * 1024));
        await TeamPeople.AssertProblemAsync(await AskAsync(player, work), HttpStatusCode.TooManyRequests, "download-limit");
    }

    [PostgresFact]
    public async Task From_object_storage_a_file_that_breaks_off_never_looks_whole()
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var work = await SeedAsync(hosts, db, hosts.Publisher());
        var bucket = new Bucket();
        await using var host = new AyrportApiFactory(hosts.Settings(hosts.People.ConnectionString, new()
        {
            ["Storage:Mode"] = "gcs", ["Storage:UploadBucket"] = "uploads", ["Storage:ReleaseBucket"] = "releases"
        }), configure: builder => builder.UseTestSubject("player", [])
            .ConfigureTestServices(services => services.AddSingleton<IProcessingStorage>(bucket)))
        { Accounts = hosts.Accounts };
        var player = host.CreateClient();
        bucket.Files[GcsWorkStorage.ReleaseKey(await db.WorkReleases.Select(r => r.Id).SingleAsync(), ReleasePackages.Work)] = Work;

        var file = await PrepareAsync(player, work);
        Assert.Equal(Work, await player.GetStringAsync(file.Address));
        using var part = await SendAsync(player, file.Address, new(4, 9));
        Assert.Equal("packed", await part.Content.ReadAsStringAsync());
        bucket.BreaksOff = true;
        await Assert.ThrowsAnyAsync<Exception>(() => player.GetStringAsync(file.Address));
    }

    private static async Task<Guid> SeedAsync(WorkHosts hosts, AyrportDbContext db, string workspace,
        WorkAudience audience = WorkAudience.Public, bool allowed = true)
    {
        var work = await PlayableWorks.SeedAsync(db, workspace, audience);
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.Download, allowed));
        await KeepAsync(hosts, db, await db.WorkReleases.Select(r => r.Id).SingleAsync(), source: true);
        return work;
    }

    /// <summary>Puts a version's packed files where its check leaves them.</summary>
    private static async Task KeepAsync(WorkHosts hosts, AyrportDbContext db, Guid release, bool source)
    {
        var record = (await db.WorkReleases.FindAsync(release))!;
        (record.PackageBytes, record.SourceBytes) = (Work.Length, source ? Source.Length : 0);
        await db.SaveChangesAsync();
        foreach (var (path, text) in new[] { (ReleasePackages.Work, Work), (ReleasePackages.Source, Source) })
        {
            if (path == ReleasePackages.Source && !source) continue;
            var target = Path.Combine(hosts.Root, "releases", release.ToString("N"), path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllTextAsync(target, text);
        }
    }

    private static string Studio(string workspace, Guid work, Guid release) =>
        $"/api/workspaces/{workspace}/works/{work}/releases/{release}/downloads";

    private static Task<HttpResponseMessage> AskAsync(HttpClient client, Guid work, string? route = null) =>
        client.PostAsync(route ?? $"/api/works/{work}/downloads", null);

    private static async Task<DownloadEndpoints.DownloadView> PrepareAsync(HttpClient client, Guid work, string? route = null)
    {
        using var answer = await AskAsync(client, work, route);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        return (await answer.Content.ReadFromJsonAsync<DownloadEndpoints.DownloadView>())!;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string address, RangeHeaderValue? range = null,
        HttpMethod? method = null)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, address);
        request.Headers.Range = range;
        return client.SendAsync(request);
    }

    private static async Task<bool> MayKeepAsync(HttpClient client, Guid work) =>
        (await client.GetFromJsonAsync<JsonElement>($"/api/works/{work}")).GetProperty("download").GetBoolean();

    private sealed class Bucket : IProcessingStorage
    {
        public Dictionary<string, string> Files { get; } = [];
        public bool BreaksOff { get; set; }
        public string UploadBucket => "uploads";
        public string ReleaseBucket => "releases";

        public async Task DownloadAsync(string bucket, string key, Stream destination, CancellationToken ct,
            long? start = null, long? end = null)
        {
            var bytes = Encoding.UTF8.GetBytes(Files[key]).AsMemory((int)(start ?? 0)..((int)(end ?? Files[key].Length - 1) + 1));
            await destination.WriteAsync(BreaksOff ? bytes[..4] : bytes, ct);
            if (BreaksOff) throw new IOException("The connection to the bucket broke off.");
        }

        public Task UploadAsync(string bucket, string key, Stream content, string contentType, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task CopyAsync(string bucket, string from, string to, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> SignReadAsync(string bucket, string key, TimeSpan ttl, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<string> SignWriteAsync(string bucket, string key, TimeSpan ttl, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task DeleteAsync(string bucket, string key, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteReleaseAsync(Guid releaseId, CancellationToken ct) => throw new NotSupportedException();
    }
}
