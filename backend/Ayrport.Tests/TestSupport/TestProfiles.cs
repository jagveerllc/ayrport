using System.Collections.Concurrent;
using Ayrport.Application.Access;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Accounts;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.TestSupport;

/// <summary>This instance's copies of profiles, which signing in and the feed of Accounts make in the running app.</summary>
public static class TestProfiles
{
    // Lazy: of two requests at once, only the one whose work is kept may start any on its own database context.
    private static readonly ConcurrentDictionary<(string Database, string Subject), Lazy<Task>> SignedIn = new();

    /// <summary>
    /// What signing in leaves behind: the person and their Teams are known, with their address as their handle. The hosts of
    /// these tests have no token for the real middleware to read.
    /// </summary>
    public static Task SignInAsync(IServiceProvider request, string subject)
    {
        var db = request.GetRequiredService<AyrportDbContext>();
        var database = db.Database.GetConnectionString()!;
        return database.Contains("Database=unused", StringComparison.Ordinal)
            ? Task.CompletedTask
            : SignedIn.GetOrAdd((database, subject), _ => new(async () =>
            {
                foreach (var workspace in await request.GetRequiredService<IWorkspaceDirectory>().ListAsync(subject))
                    await db.KnowAsync(workspace.Id, workspace.Kind == "Personal" ? subject : null, workspace.Slug);
            })).Value;
    }

    /// <summary>Stores a person (with <paramref name="sub"/>) or a Team that isn't known yet.</summary>
    public static async Task KnowAsync(this AyrportDbContext db, string id, string? sub = null, string? handle = null,
        string? name = null)
    {
        handle ??= id.Replace('_', '-').ToLowerInvariant();
        var kind = sub is null ? ProfileKinds.Team : ProfileKinds.Person;
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "Profiles" ("Id", "Kind", "Sub", "Handle", "Name", "OldHandles", "Links", "Hidden")
            VALUES ({id}, {kind}, {sub}, {handle}, {name}, ARRAY[]::text[], ARRAY[]::text[], FALSE) ON CONFLICT DO NOTHING
            """);
    }

    /// <summary>A moderator hides someone, or shows them again.</summary>
    public static Task HideAsync(this AyrportDbContext db, string id, bool hidden = true) => db.Set<Profile>()
        .Where(p => p.Id == id).ExecuteUpdateAsync(set => set.SetProperty(p => p.Hidden, hidden));

    public static async Task RelateAsync(this AyrportDbContext db, string source, string kind, string target)
    {
        db.Add(new ProfileRelation { SourceId = source, Kind = kind, TargetId = target, Since = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
    }

    public static ProfileDirectory People(this AyrportDbContext db) => new ServiceCollection().AddLogging()
        .AddScoped(_ => db)
        .AddAccounts<AyrportDbContext>(new ConfigurationBuilder().AddInMemoryCollection(TestAccounts.Settings).Build(), "ayrport")
        .AddProfiles<PublicPeople>()
        .BuildServiceProvider().GetRequiredService<ProfileDirectory>();
}

/// <summary>For handler tests: everyone has a handle and sees everyone, except the workspaces in <see cref="Unseen"/>.</summary>
public sealed class FakeMakers : IMakers
{
    public HashSet<string> Unseen { get; } = [];

    /// <summary>What a workspace or a person without a handle, or one that a moderator hid, is told.</summary>
    public ProblemException? Refusal { get; set; }

    public Task<IReadOnlyDictionary<string, Maker>> FindAsync(IReadOnlyCollection<string> workspaceIds, string? viewer,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, Maker>>(workspaceIds.Distinct().Where(id => !Unseen.Contains(id))
            .ToDictionary(id => id, Of));

    public Task<MakerPage?> FindPageAsync(string handle, CancellationToken ct = default) =>
        Task.FromResult<MakerPage?>(new(handle, null, null, null));

    public Task<string?> FindWorkspaceAsync(string handle, string? viewer, CancellationToken ct = default) =>
        Task.FromResult(handle.StartsWith("h-", StringComparison.Ordinal) && !Unseen.Contains(handle[2..]) ? handle[2..] : null);

    public static Maker Of(string workspaceId) =>
        new(new ProfileSummary(workspaceId, ProfileKinds.Team, "h-" + workspaceId, null, null), ForEveryone: true);

    public Task RequirePublicAsync(string workspaceId, CancellationToken ct = default) =>
        Refusal is null ? Task.CompletedTask : Task.FromException(Refusal);

    public Task RequirePublicPersonAsync(string subject, CancellationToken ct = default) => RequirePublicAsync(subject, ct);
}
