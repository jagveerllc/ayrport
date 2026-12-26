using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.Downloads;

namespace Ayrport.Tests.Application;

/// <summary>A workspace's usage (D5) for its editors.</summary>
public sealed class WorkspaceHandlersTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Usage_is_for_the_workspace_editors_with_this_month_counts_and_the_current_limits()
    {
        var memberships = new FakeMemberships().With("ws", "editor", WorkspaceRole.Member)
            .With("ws", "viewer", WorkspaceRole.Viewer);
        var limits = new Dictionary<string, int?> { ["games"] = 5, ["monthly_delivery_mb"] = null };
        var entitlements = new FakeEntitlements().With(new PublishingEntitlement("ws", true, Now.AddDays(3),
            Limits: limits));
        var usage = new FakeUsage { Hidden = true };
        var handler = new GetWorkspaceUsageQueryHandler(memberships, entitlements, usage);

        var view = await handler.Handle(new GetWorkspaceUsageQuery("editor", "ws"), CancellationToken.None);

        Assert.Equal(new WorkspaceUsageView(4, 2, 1, 300, 90, limits, Now.AddDays(3), true), view);
        Assert.Equal(["ws"], usage.Reads);

        Assert.Null(await handler.Handle(new GetWorkspaceUsageQuery("viewer", "ws"), CancellationToken.None));
        Assert.Null(await handler.Handle(new GetWorkspaceUsageQuery("stranger", "ws"), CancellationToken.None));
        Assert.Null(await handler.Handle(new GetWorkspaceUsageQuery(null, "ws"), CancellationToken.None));
        // Nobody who may not see it costs an entitlement lookup or a count.
        Assert.Equal(1, entitlements.Reads);
        Assert.Single(usage.Reads);
    }

    [Fact]
    public async Task Usage_without_an_entitlement_has_no_limits_and_a_control_plane_failure_propagates()
    {
        var memberships = new FakeMemberships().With("ws", "editor", WorkspaceRole.Owner);
        var entitlements = new FakeEntitlements();
        var handler = new GetWorkspaceUsageQueryHandler(memberships, entitlements, new FakeUsage());

        var view = await handler.Handle(new GetWorkspaceUsageQuery("editor", "ws"), CancellationToken.None);
        Assert.Empty(view!.Limits);
        Assert.Null(view.PaidThrough);
        Assert.False(view.Hidden);

        entitlements.Error = new InvalidOperationException("control plane down");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.Handle(new GetWorkspaceUsageQuery("editor", "ws"), CancellationToken.None));
    }

    private sealed class FakeUsage : IWorkspaceUsageStore
    {
        public List<string> Reads { get; } = [];
        public bool Hidden { get; init; }

        public Task<WorkspaceUsageCounts> GetAsync(string workspaceId, CancellationToken ct = default)
        {
            Reads.Add(workspaceId);
            return Task.FromResult(new WorkspaceUsageCounts(4, 2, 1, 300, 90, Hidden));
        }

        public Task<FilesUsage> GetFilesAsync(string workspaceId, CancellationToken ct = default) =>
            Task.FromResult(new FilesUsage(300, 90, Now));
    }
}
