using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Options;

namespace Ayrport.Application.Retention;

/// <summary>When this work's builds are removed, and why (<c>publishing-ended</c> or <c>hidden</c>).</summary>
public sealed record BuildsRemoval(string Reason, DateTimeOffset Since, DateTimeOffset RemoveAt);

/// <summary>When an inactive release is removed.</summary>
public sealed record ReleaseRemoval(Guid ReleaseId, DateTimeOffset InactiveSince, DateTimeOffset RemoveAt);

/// <summary>The studio's retention notice: nothing scheduled is <c>{builds: null, releases: []}</c>.</summary>
public sealed record WorkRetentionView(BuildsRemoval? Builds, IReadOnlyList<ReleaseRemoval> Releases);

/// <summary>
/// The retention notice for a work, for its editors (Owners, Admins, Members; no publishing right needed, since a
/// lapsed one is the point). Only categories with a period appear. A state the retention worker hasn't recorded yet
/// counts from now, so a date shown is never earlier than the one the worker will act on.
/// </summary>
public sealed record GetWorkRetentionQuery(string? Subject, string WorkspaceId, Guid WorkId)
    : IRequest<RetentionResult<WorkRetentionView>>;

public sealed class GetWorkRetentionQueryValidator : AbstractValidator<GetWorkRetentionQuery>
{
    public GetWorkRetentionQueryValidator()
    {
        RuleFor(x => x.Subject).NotEmpty();
        RuleFor(x => x.WorkspaceId).NotEmpty();
        RuleFor(x => x.WorkId).NotEmpty();
    }
}

public sealed class GetWorkRetentionQueryHandler(
    IRetentionStore store, IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements,
    IOptions<RetentionOptions> options, TimeProvider clock)
    : IRequestHandler<GetWorkRetentionQuery, RetentionResult<WorkRetentionView>>
{
    public const string PublishingEnded = "publishing-ended";
    public const string Hidden = "hidden";

    public async Task<RetentionResult<WorkRetentionView>> Handle(GetWorkRetentionQuery request,
        CancellationToken cancellationToken)
    {
        if (await store.WorkspaceOfAsync(request.WorkId, cancellationToken) != request.WorkspaceId ||
            !await StudioAccess.IsEditorAsync(memberships, request.WorkspaceId, request.Subject,
                cancellationToken) ||
            await store.GetWorkAsync(request.WorkId, cancellationToken) is not { } facts)
            return RetentionResult<WorkRetentionView>.NotFound;
        var policy = options.Value;
        var now = clock.GetUtcNow();

        BuildsRemoval? builds = null;
        if (policy.LapsedPublishingDays is { } lapsed && facts.HasBuilds)
        {
            var entitlement = await entitlements.GetAsync(facts.WorkspaceId, cancellationToken);
            if (entitlement?.IsActiveAt(now) != true)
            {
                var since = facts.PublishingLostAt ??
                    (entitlement?.PaidThrough is { } paid && paid <= now ? paid : now);
                builds = Earlier(builds, new BuildsRemoval(PublishingEnded, since, RetentionSchedule.RemoveAt(since,
                    Since(facts, RetentionCategory.LapsedPublishing), lapsed, now)));
            }
        }
        if (policy.HiddenWorksDays is { } hidden && facts.HasBuilds && facts.HiddenAt is { } hiddenAt)
        {
            builds = Earlier(builds, new BuildsRemoval(Hidden, hiddenAt, RetentionSchedule.RemoveAt(hiddenAt,
                Since(facts, RetentionCategory.HiddenWorks), hidden, now)));
        }

        var releases = new List<ReleaseRemoval>();
        if (policy.InactiveReleasesDays is { } inactive)
            foreach (var release in facts.InactiveReleases)
            {
                var since = release.InactiveSince ?? now;
                releases.Add(new ReleaseRemoval(release.Id, since, RetentionSchedule.RemoveAt(since,
                    Since(facts, RetentionCategory.InactiveReleases), inactive, now)));
            }
        return RetentionResult<WorkRetentionView>.Ok(new WorkRetentionView(builds, releases));
    }

    private static DateTimeOffset? Since(WorkRetentionFacts facts, RetentionCategory category) =>
        facts.PolicySince.TryGetValue(category, out var since) ? since : null;

    private static BuildsRemoval Earlier(BuildsRemoval? current, BuildsRemoval next) =>
        current is null || next.RemoveAt < current.RemoveAt ? next : current;
}
