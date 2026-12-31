using System.Text;
using Ayrport.Api.WorkServices;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Format;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.TestSupport;

/// <summary>
/// People, and works whose files are in local storage, on a server that gives every start a host of its own.
/// </summary>
public sealed class WorkHosts : IAsyncDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("ayrport-works-");

    public TeamPeople People { get; private set; } = null!;
    public TestAccounts Accounts => People.Accounts;
    public string Root => root.FullName;

    /// <param name="settings">What this server has besides <see cref="Settings"/>, or instead.</param>
    /// <param name="live">Whether live events of rooms are carried.</param>
    public static async Task<WorkHosts> CreateAsync(Dictionary<string, string?>? settings = null, bool live = false)
    {
        var hosts = new WorkHosts();
        hosts.People = await TeamPeople.CreateAsync((connection, subject, claims) =>
            new AyrportApiFactory(hosts.Settings(connection, settings), configure: builder =>
            {
                builder.UseTestSubject(subject, claims);
                if (live)
                    builder.ConfigureTestServices(services => services.AddHostedService(sp => sp.GetRequiredService<WorkRealtimeRelay>()));
            }));
        return hosts;
    }

    public Dictionary<string, string?> Settings(string connection, Dictionary<string, string?>? more = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = connection, ["Storage:Mode"] = "local", ["Storage:Root"] = Root,
            ["Processing:Mode"] = "disabled",
            ["WorkDelivery:Enabled"] = "true", ["WorkDelivery:Scheme"] = "https", ["WorkDelivery:RootDomain"] = "games.example.test",
            ["WorkDelivery:AppOrigin"] = "https://app.example.test"
        };
        foreach (var (key, value) in more ?? []) settings[key] = value;
        return settings;
    }

    public AyrportDbContext Db() => People.Db();

    /// <summary>The Personal workspace of someone who may publish.</summary>
    public string Publisher(string subject = "publisher", Dictionary<string, int?>? limits = null)
    {
        var workspace = Accounts.Personal(subject);
        Accounts.Publish(workspace, limits: limits);
        return workspace;
    }

    /// <summary>A published work whose active version has these files.</summary>
    public async Task<Guid> SeedAsync(AyrportDbContext db, string workspace, (string Path, string Type, string Text)[] files,
        Func<WorkContents, WorkContents>? change = null, WorkAudience audience = WorkAudience.Public, ContentRating? rating = null)
    {
        var id = await PlayableWorks.SeedAsync(db, workspace, audience, rating: rating, change: change);
        await StoreAsync(db, (await db.Works.FindAsync(id))!.ActiveReleaseId!.Value, files);
        return id;
    }

    /// <summary>Gives a version these files, in the database and in storage.</summary>
    public async Task StoreAsync(AyrportDbContext db, Guid release, params (string Path, string Type, byte[] Data)[] files)
    {
        foreach (var (path, type, data) in files)
        {
            var target = Path.Combine(Root, "releases", release.ToString("N"), path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllBytesAsync(target, data);
            if (await db.ReleaseFiles.FindAsync(release, path) is { } stored)
                (stored.Type, stored.Bytes, stored.Sha256) = (type, data.Length, AyrBuilder.Sha256(data));
            else
                db.ReleaseFiles.Add(TestVersions.File(release, path, type, data.Length, AyrBuilder.Sha256(data)));
        }
        await db.SaveChangesAsync();
    }

    public Task StoreAsync(AyrportDbContext db, Guid release, params (string Path, string Type, string Text)[] files) =>
        StoreAsync(db, release, [.. files.Select(file => (file.Path, file.Type, Encoding.UTF8.GetBytes(file.Text)))]);

    public async ValueTask DisposeAsync()
    {
        await People.DisposeAsync();
        root.Delete(recursive: true);
    }
}
