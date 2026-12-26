using Ayrport.Application.Access;
using Ayrport.Application.Workspaces;

namespace Ayrport.Api.Workspaces;

/// <summary>
/// A private catalog admits people with a workspace for this instance in Accounts; the game's own permissions still
/// apply. A successful lookup is kept for this request only, never across session checks.
/// </summary>
internal sealed class PrivatePlayerAdmission(IWorkspaceDirectory workspaces) : IPlayerAdmission
{
    private string? checkedSubject;

    public async Task<bool> AdmittedAsync(string? subject, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(subject)) return false;
        if (subject == checkedSubject) return true;
        if ((await workspaces.ListAsync(subject, ct)).Count == 0) return false;
        checkedSubject = subject;
        return true;
    }
}
