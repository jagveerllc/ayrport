namespace Ayrport.Application.Publishing;

public interface IGameReleaseStore
{
    /// <summary>The game's release (a validated one only, when <paramref name="validatedOnly"/>).</summary>
    Task<IEditableRelease?> FindReleaseAsync(Guid gameId, Guid releaseId, bool validatedOnly, bool edit,
        CancellationToken ct = default);

    /// <summary>The game's validated releases, newest first.</summary>
    Task<IReadOnlyList<IEditableRelease>> ListValidatedReleasesAsync(Guid gameId, CancellationToken ct = default,
        int offset = 0, int limit = int.MaxValue);

    /// <summary>Each release's total file size; releases without files are left out.</summary>
    Task<IReadOnlyDictionary<Guid, long>> ReleaseSizesAsync(IReadOnlyCollection<Guid> releaseIds,
        CancellationToken ct = default);

    /// <summary>
    /// Claims a release for activation, in the caller's transaction: if it is still validated,
    /// its row is locked and its inactive-release clock cleared, so the retention policy's removal of inactive releases,
    /// which re-checks that clock on the row itself, waits for the write and then passes it by. False when the
    /// release is no longer validated (removed meanwhile).
    /// </summary>
    Task<bool> ClaimReleaseAsync(Guid gameId, Guid releaseId, CancellationToken ct = default);

    /// <summary>
    /// Starts the inactive-release clock of the game's previous active release as of <paramref name="now"/>, unless
    /// it already runs.
    /// </summary>
    Task DeactivateAsync(Guid releaseId, DateTimeOffset now, CancellationToken ct = default);
    /// <summary>Within activation's transaction, apply the complete preview set of an approved paid release.</summary>
    Task<bool> BindApprovedPreviewsAsync(Guid gameId, Guid releaseId, DateTimeOffset now, CancellationToken ct);
}
