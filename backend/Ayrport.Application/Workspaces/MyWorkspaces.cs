using Ayrport.Application.Access;
using MediatR;

namespace Ayrport.Application.Workspaces;

/// <summary>
/// A workspace as <c>GET /api/workspaces</c> lists it for one person, from Accounts.
/// <see cref="Kind"/> is <c>Personal</c> or <c>Team</c>; <see cref="Role"/> the person's role.
/// </summary>
public sealed record WorkspaceView(string Id, string Slug, string Name, string Kind, string Role,
    bool CanPublish, DateTimeOffset? PaidThrough)
{
    /// <summary>Accounts' ID, which is the only one here. The shared pages of every app read it under this name.</summary>
    public string ExternalId => Id;

    public WorkspacePlanView Entitlements { get; init; } = new();
}

/// <summary>
/// The plan in the shape the shared pages of every app read. Every workspace may open Ayrport. What it may publish is
/// <see cref="WorkspaceView.CanPublish"/>.
/// </summary>
public sealed record WorkspacePlanView
{
    public string Tier => "";
    public IReadOnlyList<string> Features => [];
    public IReadOnlyDictionary<string, int?> Limits { get; init; } = new Dictionary<string, int?>();
    public bool Included => true;
}

/// <summary>The workspaces a person belongs to, asked from Accounts on every call.</summary>
public interface IWorkspaceDirectory
{
    /// <summary>One workspace as its member sees it; null when they aren't a member.</summary>
    Task<WorkspaceView?> FindAsync(string subject, string workspaceId, CancellationToken ct = default);

    /// <summary>Every workspace the person belongs to, in the order of Accounts.</summary>
    Task<IReadOnlyList<WorkspaceView>> ListAsync(string subject, CancellationToken ct = default);
}

/// <summary><c>GET /api/workspaces</c>: the caller's workspaces.</summary>
public sealed record ListMyWorkspacesQuery(string Subject) : IRequest<IReadOnlyList<WorkspaceView>>;

public sealed class ListMyWorkspacesQueryHandler(IWorkspaceDirectory directory, IWorkspaceEntitlements entitlements,
    FoundingCatalogOptions? founding = null)
    : IRequestHandler<ListMyWorkspacesQuery, IReadOnlyList<WorkspaceView>>
{
    public async Task<IReadOnlyList<WorkspaceView>> Handle(ListMyWorkspacesQuery request,
        CancellationToken cancellationToken)
    {
        var workspaces = await directory.ListAsync(request.Subject, cancellationToken);
        var plans = await entitlements.GetManyAsync(workspaces.Select(w => w.Id).ToArray(), cancellationToken);
        return workspaces.Select(w => w with
        {
            CanPublish = w.CanPublish && founding?.Allows(request.Subject, w.Id) != false,
            Entitlements = plans.GetValueOrDefault(w.Id)?.Limits is { } limits ? new() { Limits = limits } : w.Entitlements
        }).ToArray();
    }
}
