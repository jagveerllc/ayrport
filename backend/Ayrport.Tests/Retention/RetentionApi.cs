using System.Security.Claims;
using System.Text.Encodings.Web;
using Ayrport.Api.Storage;
using Ayrport.Application.Retention;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Problems;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Retention;

/// <summary>
/// The real API on a fresh PostgreSQL database with local storage, a clock the test moves, and the retention settings
/// a test gives it. Each request names its caller in <c>X-Test-Subject</c>. The workspace has an Owner, a Member and a
/// Viewer; releases are seeded with their files on disk.
/// </summary>
public sealed class RetentionApi : IAsyncDisposable
{
    public const string Owner = "retention-owner";
    public const string Member = "retention-member";
    public const string Viewer = "retention-viewer";
    public const string Stranger = "retention-stranger";

    private readonly AyrportApiFactory factory;
    private readonly TemporaryDatabase database;

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "ayrport-retention-" + Guid.NewGuid().ToString("N"));
    public TestAccounts Accounts { get; } = new();
    public string WorkspaceId { get; }
    public HttpClient Client { get; }
    public TestClock Clock { get; } = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));

    private RetentionApi(TemporaryDatabase database, Dictionary<string, string?> retention,
        Action<IServiceCollection>? services)
    {
        this.database = database;
        Directory.CreateDirectory(Root);
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = database.ConnectionString,
            ["Storage:Mode"] = "local",
            ["Storage:Root"] = Root,
            ["Processing:Mode"] = "disabled",
        };
        foreach (var (key, value) in retention)
            settings[key] = value;
        WorkspaceId = Accounts.Team("retention", Owner, (Member, WorkspaceRole.Member), (Viewer, WorkspaceRole.Viewer));
        Accounts.Publish(WorkspaceId);
        factory = new AyrportApiFactory(settings, configure: builder => builder.ConfigureTestServices(collection =>
        {
            collection.AddSingleton<TimeProvider>(Clock);
            collection.AddAuthentication(options =>
                {
                    options.DefaultScheme = HeaderSubject.SchemeName;
                    options.DefaultAuthenticateScheme = HeaderSubject.SchemeName;
                    options.DefaultChallengeScheme = HeaderSubject.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, HeaderSubject>(HeaderSubject.SchemeName, _ => { });
            services?.Invoke(collection);
        })) { Accounts = Accounts };
        Client = factory.CreateClient();
    }

    public static async Task<RetentionApi> StartAsync(Dictionary<string, string?>? retention = null,
        Action<IServiceCollection>? services = null)
    {
        var connection = PostgresFactAttribute.ServerConnectionString;
        var database = await TemporaryDatabase.CreateAsync(connection);
        await using (var migration = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options))
            await migration.Database.MigrateAsync();
        return new RetentionApi(database, retention ?? [], services);
    }

    public IServiceProvider Services => factory.Services;

    public async Task<T> DbAsync<T>(Func<AyrportDbContext, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AyrportDbContext>());
    }

    public Task DbAsync(Func<AyrportDbContext, Task> action) => DbAsync(async db => { await action(db); return 0; });

    /// <summary>One pass of the retention worker, now.</summary>
    public Task<RetentionPass> PassAsync() =>
        factory.Services.GetRequiredService<RetentionSweep>().RunAsync(CancellationToken.None);

    /// <summary>The workspace's publishing right ends now (or at <paramref name="paidThrough"/>).</summary>
    public void Lapse(DateTimeOffset? paidThrough = null) =>
        Accounts.Publish(WorkspaceId, paidThrough ?? Clock.GetUtcNow());

    public void Restore() => Accounts.Publish(WorkspaceId);

    /// <summary>A Team work whose active release has <paramref name="files"/> on disk. Returns it and its release.</summary>
    public async Task<(Guid Work, Guid Release)> WorkAsync(params (string Path, string Text)[] files)
    {
        var workId = Guid.NewGuid();
        var now = Clock.GetUtcNow();
        await DbAsync(async db =>
        {
            await db.KnowAsync(WorkspaceId, handle: "retention");
            db.Works.Add(new WorkRecord
            {
                Id = workId, WorkspaceId = WorkspaceId, Slug = "retained-" + workId.ToString("N")[..8],
                Title = "Retained", Description = "A game", Audience = WorkAudience.Team, IsPublished = true,
                CreatedAt = now, UpdatedAt = now
            });
            await db.SaveChangesAsync();
        });
        var release = await ReleaseAsync(workId, files.Length == 0
            ? [("index.html", "<html>game</html>"), ("ayrport-game.json", ArtifactOutput.DefaultManifest)]
            : files);
        await DbAsync(db => db.Works.Where(g => g.Id == workId)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.ActiveReleaseId, release)));
        await DbAsync(db => db.WorkReleases.Where(r => r.Id == release)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.InactiveSince, (DateTimeOffset?)null)));
        return (workId, release);
    }

    /// <summary>A validated release of the work (inactive from now), its files on disk.</summary>
    public async Task<Guid> ReleaseAsync(Guid workId, params (string Path, string Text)[] files)
    {
        var releaseId = Guid.NewGuid();
        var now = Clock.GetUtcNow();
        var directory = Path.Combine(Root, "releases", releaseId.ToString("N"));
        foreach (var (path, text) in files.Length == 0
            ? [("index.html", "<html>v2</html>"), ("ayrport-game.json", ArtifactOutput.DefaultManifest)]
            : files)
        {
            var full = Path.Combine(directory, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text);
        }
        await DbAsync(async db =>
        {
            db.WorkReleases.Add(new WorkReleaseRecord
            {
                Id = releaseId, WorkId = workId, Sha256 = Convert.ToHexStringLower(releaseId.ToByteArray()).PadRight(64, '0'),
                StorageKey = "releases/" + releaseId.ToString("N"), IsValidated = true, CreatedAt = now,
                ArtifactJson = ArtifactOutput.DefaultManifest,
                ValidatedAt = now, InactiveSince = now
            });
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                db.ReleaseFiles.Add(new ReleaseFileRecord
                {
                    ReleaseId = releaseId,
                    Path = Path.GetRelativePath(directory, file).Replace(Path.DirectorySeparatorChar, '/'),
                    Bytes = new FileInfo(file).Length, Sha256 = new string('b', 64)
                });
            await db.SaveChangesAsync();
        });
        return releaseId;
    }

    /// <summary>A ready image of the work with one rendition on disk.</summary>
    public async Task<Guid> ImageAsync(Guid workId)
    {
        var mediaId = Guid.NewGuid();
        var directory = Path.Combine(Root, "media", mediaId.ToString("N"));
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, "full.webp"), new byte[100]);
        await DbAsync(async db =>
        {
            db.WorkMedia.Add(new WorkMediaRecord
            {
                Id = mediaId, WorkId = workId, Kind = WorkMediaKind.Screenshot, AltText = "A screenshot",
                Status = WorkMediaStatus.Ready, SourceFormat = ImageFormat.Png, SourceWidth = 640, SourceHeight = 360,
                SourceBytes = 100, SourceSha256 = new string('c', 64), CreatedBySubject = Owner,
                CreatedAt = Clock.GetUtcNow()
            });
            db.WorkMediaRenditions.Add(new WorkMediaRenditionRecord
            {
                MediaId = mediaId, Name = "full", Width = 640, Height = 360, Bytes = 100, Sha256 = new string('d', 64)
            });
            await db.SaveChangesAsync();
        });
        return mediaId;
    }

    /// <summary>As a moderator hides it in Accounts.</summary>
    public Task HideAsync(Guid workId, DateTimeOffset at) => DbAsync(db => db.Works.Where(g => g.Id == workId)
        .ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, at)));

    public string ReleaseDirectory(Guid releaseId) => Path.Combine(Root, "releases", releaseId.ToString("N"));

    public string Studio(Guid workId) => $"/api/workspaces/{WorkspaceId}/works/{workId}";

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? subject,
        HttpContent? content = null, string? host = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (subject is not null)
            request.Headers.Add(HeaderSubject.Header, subject);
        if (host is not null)
            request.Headers.Host = host;
        return Client.SendAsync(request);
    }

    public Task<HttpResponseMessage> GetAsync(string path, string? subject, string? host = null) =>
        SendAsync(HttpMethod.Get, path, subject, host: host);

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await factory.DisposeAsync();
        await database.DisposeAsync();
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }

    private sealed class HeaderSubject(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "HeaderSubject";
        public const string Header = "X-Test-Subject";

        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[Header].ToString() is not { Length: > 0 } subject) return AuthenticateResult.NoResult();
            await TestProfiles.SignInAsync(Context.RequestServices, subject);
            await TestAuthentication.ReadTokenAsync(Context, subject);
            return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(
                new ClaimsIdentity([new Claim("sub", subject)], SchemeName)), SchemeName));
        }
    }
}

/// <summary>A clock tests move by hand.</summary>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset now = start;

    public override DateTimeOffset GetUtcNow() => now;

    public void Advance(TimeSpan by) => now += by;

    public void Set(DateTimeOffset at) => now = at;
}

/// <summary>Standings a test sets per workspace, or an outage of Accounts.</summary>
public sealed class ScriptedStandings : IWorkspaceStandings
{
    public Dictionary<string, WorkspaceStanding> Standings { get; } = new(StringComparer.Ordinal);
    public bool Down { get; set; }

    public Task<IReadOnlyDictionary<string, WorkspaceStanding>> GetStandingsAsync(
        IReadOnlyCollection<string> workspaceIds, DateTimeOffset now, CancellationToken ct = default) =>
        Down
            ? throw new AccountsUnavailableException(new HttpRequestException("Accounts is down."))
            : Task.FromResult<IReadOnlyDictionary<string, WorkspaceStanding>>(workspaceIds.ToDictionary(id => id,
                id => Standings.GetValueOrDefault(id, new WorkspaceStanding(true, null)), StringComparer.Ordinal));
}
