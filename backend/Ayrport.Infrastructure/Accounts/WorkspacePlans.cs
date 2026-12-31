using Ayrport.Application.Ai;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Workspaces;

namespace Ayrport.Infrastructure.Accounts;

/// <inheritdoc cref="IWorkspacePlans"/>
public sealed class WorkspacePlans(WorkspaceClient accounts, AppInstance app, TimeProvider clock) : IWorkspacePlans
{
    public async Task<WorkspaceEntitlements?> GetAsync(string subject, string workspaceId, CancellationToken ct = default)
    {
        if (await accounts.ReadWorkspacesAsync(subject, ct) is not { } list) return null;
        var (workspaces, error) = WorkspaceClaims.Parse(list, app.Id);
        if (workspaces is null)
            throw new AccountsUnavailableException(new HttpRequestException("Accounts returned unusable workspaces: " + error));
        return workspaces.FirstOrDefault(w => w.Id == workspaceId)?.Entitlements.At(clock.GetUtcNow());
    }
}
