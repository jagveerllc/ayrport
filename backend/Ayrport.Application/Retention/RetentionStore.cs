using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;

namespace Ayrport.Application.Retention;

/// <summary>A validated release that isn't its work's active one.</summary>
public sealed record InactiveRelease(Guid Id, DateTimeOffset? InactiveSince);

/// <summary>What the studio's retention notice is computed from.</summary>
public sealed record WorkRetentionFacts(
    string WorkspaceId, bool HasBuilds, DateTimeOffset? HiddenAt,
    DateTimeOffset? PublishingLostAt, IReadOnlyList<InactiveRelease> InactiveReleases,
    IReadOnlyDictionary<RetentionCategory, DateTimeOffset> PolicySince);

/// <summary>A validated release's files, for the editors' package download.</summary>
public sealed record ReleasePackageFiles(Guid ReleaseId, string WorkSlug, IReadOnlyList<PackageFile> Files);

/// <summary>The retention policy's reads for the studio.</summary>
public interface IRetentionStore
{
    /// <summary>The facts for a work that isn't retired, or null.</summary>
    Task<WorkRetentionFacts?> GetWorkAsync(Guid workId, CancellationToken ct = default);

    /// <summary>A validated release of a work that isn't retired, with its files, or null.</summary>
    Task<ReleasePackageFiles?> GetPackageAsync(Guid workId, Guid releaseId, CancellationToken ct = default);

    /// <summary>The owning workspace of a work that isn't retired, or null.</summary>
    Task<string?> WorkspaceOfAsync(Guid workId, CancellationToken ct = default);
}

/// <summary>Whether a workspace may publish now, as Accounts says.</summary>
/// <param name="Active">The publishing right is active now.</param>
/// <param name="EndedAt">When an inactive right ended, when that is known (a past paid-through time).</param>
/// <param name="Unconfirmed">
/// Accounts doesn't know the workspace, suspended it or deleted it. That is no lapse, so no period runs.
/// </param>
public sealed record WorkspaceStanding(bool Active, DateTimeOffset? EndedAt, bool Unconfirmed = false)
{
    /// <summary>Its publishing right has lapsed.</summary>
    public bool Ended => !Active && !Unconfirmed;
}

/// <summary>Reads <see cref="WorkspaceStanding"/> for up to 100 workspaces at a time; an outage throws.</summary>
public interface IWorkspaceStandings
{
    Task<IReadOnlyDictionary<string, WorkspaceStanding>> GetStandingsAsync(IReadOnlyCollection<string> workspaceIds,
        DateTimeOffset now, CancellationToken ct = default);
}

public enum RetentionOutcome { Ok, NotFound }

public sealed record RetentionResult<T>(RetentionOutcome Outcome, T? Value)
{
    public static RetentionResult<T> Ok(T value) => new(RetentionOutcome.Ok, value);
    public static readonly RetentionResult<T> NotFound = new(RetentionOutcome.NotFound, default);
}
