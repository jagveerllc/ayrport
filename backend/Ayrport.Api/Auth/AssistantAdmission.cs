using System.Security.Claims;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.SignIn;
using Jagveer.Platform.Runtime.Workspaces;

namespace Ayrport.Api.Auth;

/// <summary>
/// Connected assistants. Ayrport keeps no copy of people and workspaces, so what Accounts says about the connection is
/// all there is to know.
/// </summary>
internal sealed class AssistantAdmission : IConnectionAdmission
{
    /// <summary>The feature of a plan that lets a workspace publish.</summary>
    private const string Publishing = "publish_games";

    public Task<IEnumerable<Claim>?> AdmitAsync(Connection connection, ClaimedWorkspace workspace, CancellationToken ct) =>
        Task.FromResult<IEnumerable<Claim>?>(AgentGrant.Claims(new WorkspaceView(workspace.Id, workspace.Slug, workspace.Name,
            workspace.Kind, workspace.Role, workspace.Entitlements.HasFeature(Publishing), null)));
}
