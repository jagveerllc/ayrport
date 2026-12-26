using System.Security.Claims;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;

namespace Ayrport.Api.Auth;

/// <summary>
/// What an API key or a connected assistant may do: it acts for one person in one workspace, with the role and
/// publishing right the person has there now. It is in the caller's claims.
/// </summary>
/// <param name="Kind"><c>personal</c> or <c>team</c>.</param>
/// <param name="Role"><c>owner</c>, <c>admin</c>, <c>member</c> or <c>viewer</c>.</param>
internal sealed record AgentGrant(string Subject, string WorkspaceId, string Name, string Slug, string Kind, string Role,
    IReadOnlySet<string> Scopes, bool IsApiKey)
{
    private const string NameClaim = "workspace_name";
    private const string SlugClaim = "workspace_slug";
    private const string KindClaim = "workspace_kind";
    private const string RoleClaim = "workspace_role";
    private const string MayClaim = "workspace_may";

    public bool Editor => Role != "viewer";

    public bool CanWrite => Scopes.Contains(AgentScopes.Write);

    public bool CanPublish => Scopes.Contains(AgentScopes.Publish);

    public static IEnumerable<Claim> Claims(WorkspaceView workspace) =>
    [
        new(NameClaim, workspace.Name), new(SlugClaim, workspace.Slug), new(KindClaim, workspace.Kind.ToLowerInvariant()),
        new(RoleClaim, workspace.Role.ToLowerInvariant()), .. AgentScopes.For(workspace).Select(scope => new Claim(MayClaim, scope))
    ];

    /// <summary>Null for a person, and for a caller that isn't signed in.</summary>
    public static AgentGrant? Of(ClaimsPrincipal user)
    {
        if (user.AgentWorkspaceId() is not { } workspace) return null;
        string Read(string claim) => user.FindFirstValue(claim) ??
            throw new InvalidOperationException($"The caller has no {claim}.");
        return new(Read("sub"), workspace, Read(NameClaim), Read(SlugClaim), Read(KindClaim), Read(RoleClaim),
            AgentScopes.All.Where(scope => user.HasScope(scope) && user.HasClaim(MayClaim, scope)).ToHashSet(StringComparer.Ordinal),
            user.IsKey());
    }
}

internal static class AgentRequests
{
    /// <summary>A key that may write but not publish changes drafts only.</summary>
    public static bool DraftOnly(this HttpContext http) => http.User.IsKey() && !http.User.HasScope(AgentScopes.Publish);

    /// <summary>
    /// Looks up in Accounts, on each request, what the person of an API key is in its workspace now. A key of somebody who left
    /// is refused, and another workspace of theirs isn't found with it. After <c>UseAccounts()</c>.
    /// </summary>
    public static IApplicationBuilder UseAgentGrants(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        var user = http.User;
        if (user.AgentWorkspaceId() is not { } workspaceId)
        {
            await next(http);
            return;
        }
        if (http.Request.RouteValues["workspaceId"] is string asked && asked != workspaceId)
            throw new Jagveer.Platform.Contracts.Problems.RuleException(StatusCodes.Status404NotFound);
        if (user.IsKey())
        {
            var workspaces = http.RequestServices.GetRequiredService<IWorkspaceDirectory>();
            if (await workspaces.FindAsync(user.Subject()!, workspaceId, http.RequestAborted) is not { } workspace)
            {
                BearerChallenge.Write(http);
                return;
            }
            user.AddIdentity(new ClaimsIdentity(AgentGrant.Claims(workspace)));
        }
        await next(http);
    });
}
