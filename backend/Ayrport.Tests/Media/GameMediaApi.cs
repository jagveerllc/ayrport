using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Ayrport.Api.Storage;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Ayrport.Processor;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Media;

/// <summary>
/// The real API on a fresh PostgreSQL database (on the <c>AYRPORT_TEST_POSTGRES</c> server) with local storage and
/// local processing, where the processor runs in-process instead of as a child. Its own database keeps the
/// pipeline's queue and the cleanup sweep to this test's rows. Each request names its caller in <c>X-Test-Subject</c>; none
/// is anonymous.
/// </summary>
public sealed class GameMediaApi : IAsyncDisposable
{
    public const string Owner = "media-owner";
    public const string Viewer = "media-viewer";
    public const string Stranger = "media-stranger";
    public const string Guest = "media-guest";

    private readonly AyrportApiFactory factory;
    private readonly TemporaryDatabase database;

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "ayrport-media-api-" + Guid.NewGuid().ToString("N"));
    public TestAccounts Accounts { get; } = new();
    public string WorkspaceId { get; }
    public HttpClient Client { get; }

    private GameMediaApi(TemporaryDatabase database, string storageMode, bool native, bool studioMedia, bool track, bool projects)
    {
        this.database = database;
        WorkspaceId = Accounts.Team("media", Owner, (Viewer, WorkspaceRole.Viewer));
        Accounts.Publish(WorkspaceId);
        Directory.CreateDirectory(Root);
        factory = new AyrportApiFactory(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = database.ConnectionString,
            ["Catalog:EnabledKinds:0"] = track ? "track" : native ? "image" : "game",
            ["Catalog:EnabledKinds:1"] = "story",
            ["StudioMedia:Enabled"] = studioMedia.ToString(), ["Projects:Enabled"] = projects.ToString(),
            ["Storage:Mode"] = storageMode,
            ["Storage:Root"] = Root,
            ["Processing:Mode"] = storageMode == "local" ? "local" : "disabled",
            ["Processing:ProcessorPath"] = Path.Combine(AppContext.BaseDirectory, "Ayrport.Processor.dll"),
            ["GameDelivery:Enabled"] = "false"
        }, configure: builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IMediaProcessorRunner, InProcessRunner>();
            services.AddAuthentication(options =>
                {
                    options.DefaultScheme = HeaderSubject.SchemeName;
                    options.DefaultAuthenticateScheme = HeaderSubject.SchemeName;
                    options.DefaultChallengeScheme = HeaderSubject.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, HeaderSubject>(HeaderSubject.SchemeName, _ => { });
        })) { Accounts = Accounts };
        Client = factory.CreateClient();
    }

    public static async Task<GameMediaApi> StartAsync(string storageMode = "local", bool native = false,
        bool studioMedia = false, bool track = false, bool projects = false)
    {
        var connection = PostgresFactAttribute.ServerConnectionString;
        var database = await TemporaryDatabase.CreateAsync(connection);
        await using (var migration = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options))
            await migration.Database.MigrateAsync();
        var api = new GameMediaApi(database, storageMode, native, studioMedia, track, projects);
        await api.DbAsync(db => db.KnowAsync(api.WorkspaceId));
        return api;
    }

    public IServiceProvider Services => factory.Services;

    // A second host shares the fixtures and files but uses Ayrport's real bearer authentication.
    public AyrportApiFactory KeyServer(bool storyUploads = true, Dictionary<string, string?>? settings = null) => new(new(settings ?? [])
    {
        ["ConnectionStrings:Database"] = database.ConnectionString,
        ["Stories:Uploads"] = storyUploads.ToString(),
        ["Storage:Mode"] = "local",
        ["Storage:Root"] = Root,
        ["Processing:Mode"] = "local",
        ["GameDelivery:Enabled"] = settings?.GetValueOrDefault("GameDelivery:Enabled") ?? "false"
    }) { Accounts = Accounts };

    public async Task<T> DbAsync<T>(Func<AyrportDbContext, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AyrportDbContext>());
    }

    public Task DbAsync(Func<AyrportDbContext, Task> action) => DbAsync(async db => { await action(db); return 0; });

    /// <summary>A game with a validated active release.</summary>
    public Task<Guid> CreateGameAsync(GameAudience audience, bool published, bool hidden = false,
        bool story = false) => DbAsync(async db =>
    {
        var now = DateTimeOffset.UtcNow;
        var gameId = Guid.NewGuid();
        var releaseId = Guid.NewGuid();
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(releaseId.ToByteArray()));
        var metadata = story ? new WorkMetadata
        {
            Author = "Ada", Language = "en", Minutes = 3
        } : null;
        db.Games.Add(new GameRecord
        {
            Kind = story ? PublicationKinds.Story : PublicationKinds.Game, Work = metadata, LiveWork = metadata,
            Id = gameId, WorkspaceId = WorkspaceId, Slug = "media-" + gameId.ToString("N"), Title = "Media game",
            Description = "A test game", LiveTitle = "Media game", LiveDescription = "A test game",
            Audience = audience, IsPublished = published,
            HiddenAt = hidden ? now : null, CreatedAt = now, UpdatedAt = now
        });
        await db.SaveChangesAsync();
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = releaseId, GameId = gameId, Sha256 = sha, StorageKey = "releases/test", IsValidated = true,
            ArtifactJson = story ? null : Ayrport.Application.Works.ArtifactOutput.DefaultManifest,
            CreatedAt = now, ValidatedAt = now
        });
        await db.SaveChangesAsync();
        await db.Games.Where(g => g.Id == gameId)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.ActiveReleaseId, releaseId));
        return gameId;
    });

    public Task<GameRecord> GameAsync(Guid gameId) =>
        DbAsync(db => db.Games.AsNoTracking().SingleAsync(g => g.Id == gameId));

    public string StudioBase(Guid gameId) => $"/api/workspaces/{WorkspaceId}/games/{gameId}/media";

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? subject,
        HttpContent? content = null, Action<HttpRequestMessage>? configure = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (subject is not null)
            request.Headers.Add(HeaderSubject.Header, subject);
        configure?.Invoke(request);
        return Client.SendAsync(request);
    }

    public Task<HttpResponseMessage> GetAsync(string path, string? subject) => SendAsync(HttpMethod.Get, path, subject);

    public static MultipartFormDataContent Form(byte[] file, string kind, string? altText,
        string? caption = null, string fileName = "image.png")
    {
        var form = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(part, "file", fileName);
        form.Add(new StringContent(kind), "kind");
        if (altText is not null) form.Add(new StringContent(altText), "altText");
        if (caption is not null) form.Add(new StringContent(caption), "caption");
        return form;
    }

    public Task<HttpResponseMessage> UploadAsync(Guid gameId, byte[] file, string kind = "screenshot",
        string? altText = "A starship over a moon", string? caption = null, string subject = Owner) =>
        SendAsync(HttpMethod.Post, StudioBase(gameId), subject, Form(file, kind, altText, caption));

    /// <summary>Runs the local media pipeline until no upload is waiting.</summary>
    public async Task<int> ProcessAllAsync()
    {
        var processing = factory.Services.GetRequiredService<LocalMediaProcessing>();
        var count = 0;
        while (await processing.ProcessNextAsync(CancellationToken.None)) count++;
        return count;
    }

    public Task<int> SweepAsync() =>
        factory.Services.GetRequiredService<GameMediaCleanup>().SweepAsync(CancellationToken.None);

    /// <summary>Uploads and processes one image, returning its id once ready.</summary>
    public async Task<Guid> ReadyImageAsync(Guid gameId, string kind = "screenshot", byte[]? file = null,
        string altText = "A starship over a moon", string? caption = "Lift off")
    {
        using var response = await UploadAsync(gameId, file ?? TestImages.Png(1280, 720), kind, altText,
            kind == "logo" ? null : caption);
        if (response.StatusCode != System.Net.HttpStatusCode.Accepted)
            throw new InvalidOperationException(await response.Content.ReadAsStringAsync());
        var item = await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<StudioMediaView>(
            response.Content, Json);
        await ProcessAllAsync();
        return item!.Id;
    }

    public static System.Text.Json.JsonSerializerOptions Json { get; } = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await factory.DisposeAsync();
        await database.DisposeAsync();
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }

    private sealed class InProcessRunner : IMediaProcessorRunner
    {
        public Task RunAsync(string source, string outputDirectory, MediaProfile profile, CancellationToken ct) =>
            MediaProcessor.ProcessAsync(source, outputDirectory, profile, ct);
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
            await TestAuthentication.ReadTokenAsync(Context, subject);
            return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(
                new ClaimsIdentity([new Claim("sub", subject)], SchemeName)), SchemeName));
        }
    }
}
