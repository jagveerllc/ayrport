namespace Ayrport.Application.Publishing;

public interface IWorkReleaseStore
{
    /// <summary>The work's release (a validated one only, when <paramref name="validatedOnly"/>).</summary>
    Task<IEditableRelease?> FindReleaseAsync(Guid workId, Guid releaseId, bool validatedOnly, bool edit,
        CancellationToken ct = default);

    /// <summary>The work's validated releases, newest first.</summary>
    Task<IReadOnlyList<IEditableRelease>> ListValidatedReleasesAsync(Guid workId, CancellationToken ct = default,
        int offset = 0, int limit = int.MaxValue);

    /// <summary>What is in a validated release of the work, the newest without <paramref name="releaseId"/>.</summary>
    Task<StoredVersion?> ReadAsync(Guid workId, Guid? releaseId, CancellationToken ct = default);

    /// <summary>What the files of each release weigh together; releases without files are left out.</summary>
    Task<IReadOnlyDictionary<Guid, long>> ReleaseSizesAsync(IReadOnlyCollection<Guid> releaseIds,
        CancellationToken ct = default);

    /// <summary>
    /// Claims a release for activation, in the caller's transaction: if it is still validated,
    /// its row is locked and its inactive-release clock cleared, so the retention policy's removal of inactive releases,
    /// which re-checks that clock on the row itself, waits for the write and then passes it by. False when the
    /// release is no longer validated (removed meanwhile).
    /// </summary>
    Task<bool> ClaimReleaseAsync(Guid workId, Guid releaseId, CancellationToken ct = default);

    /// <summary>
    /// Starts the inactive-release clock of the work's previous active release as of <paramref name="now"/>, unless
    /// it already runs.
    /// </summary>
    Task DeactivateAsync(Guid releaseId, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>
    /// The previews of the version that just became active, in the caller's transaction. One that an earlier version had by
    /// the same name stays the same preview: who saw or won it, and whether its maker turned it off.
    /// </summary>
    Task ShowPreviewsAsync(Guid workId, Guid releaseId, IReadOnlyList<WorkPreview> previews, CancellationToken ct = default);
}
