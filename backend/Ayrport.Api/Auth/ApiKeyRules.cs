using Ayrport.Application.Workspaces;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.Keys;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Auth;

/// <summary>What people's API keys may do. Accounts is asked who they are in the workspace, each time.</summary>
internal sealed class ApiKeyRules(IWorkspaceDirectory workspaces, AyrportDbContext db) : IApiKeyRules
{
    public async Task<KeyPermit?> FindAsync(string sub, string workspace, bool making, CancellationToken ct) =>
        (await workspaces.ListAsync(sub, ct)).SingleOrDefault(w => w.Slug == workspace) is { } member
            ? new(member.Id, AgentScopes.For(member), member.Role is "Owner" or "Admin")
            : null;

    /// <summary>The name or handle they chose to show. A member who has neither yet stays unnamed.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ReadNamesAsync(IReadOnlyCollection<string> subs, CancellationToken ct) =>
        await db.Set<Profile>().Where(p => p.Sub != null && subs.Contains(p.Sub) && !p.Hidden && (p.Name ?? p.Handle) != null)
            .ToDictionaryAsync(p => p.Sub!, p => p.Name ?? "@" + p.Handle, ct);
}
