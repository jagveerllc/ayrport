using System.Data;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Publishing;

public sealed record WorkReleaseView(Guid Id, DateTimeOffset CreatedAt, string Sha256, long Bytes,
    string? Version = null, string? Notes = null, ArtifactProfile? Artifact = null);

internal static class ReleaseViews
{
    public static async Task<IReadOnlyList<WorkReleaseView>> ListAsync(
        IReadOnlyList<IEditableRelease> releases, IWorkReleaseStore store, CancellationToken ct)
    {
        var sizes = await store.ReleaseSizesAsync(releases.Select(r => r.Id).ToList(), ct);
        return releases.Select(release => new WorkReleaseView(release.Id, release.CreatedAt, release.Sha256,
            sizes.GetValueOrDefault(release.Id), release.Version, release.Notes, ArtifactProfile.Read(release.ArtifactJson))).ToList();
    }
}

internal static class StudioViewers
{
    /// <summary>The work exists, belongs to the path's workspace, and the caller edits there (not a Viewer).</summary>
    public static async Task<IEditableWork?> FindAsync(IStudioWorkStore store, IWorkspaceMemberships memberships,
        string? subject, string workspaceId, Guid workId, bool edit, CancellationToken ct)
    {
        var work = await store.FindAsync(workId, edit, ct);
        return work is not null && work.WorkspaceId == workspaceId &&
            await StudioAccess.IsEditorAsync(memberships, workspaceId, subject, ct) ? work : null;
    }
}

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/works/{workId}/releases</c>: the work's validated releases, newest first,
/// with sizes, version labels and notes.
/// </summary>
public sealed record ListReleasesQuery(string? Subject, string WorkspaceId, Guid WorkId,
    int Offset = 0, int Limit = int.MaxValue)
    : IRequest<StudioResult<IReadOnlyList<WorkReleaseView>>>;

public sealed class ListReleasesQueryHandler(
    IStudioWorkStore store, IWorkReleaseStore releaseStore, IWorkspaceMemberships memberships)
    : IRequestHandler<ListReleasesQuery, StudioResult<IReadOnlyList<WorkReleaseView>>>
{
    public async Task<StudioResult<IReadOnlyList<WorkReleaseView>>> Handle(ListReleasesQuery request,
        CancellationToken cancellationToken)
    {
        var work = await StudioViewers.FindAsync(store, memberships, request.Subject, request.WorkspaceId,
            request.WorkId, edit: false, cancellationToken);
        if (work is null)
            return StudioOutcome.NotFound;
        var releases = await releaseStore.ListValidatedReleasesAsync(request.WorkId, cancellationToken,
            request.Offset, request.Limit);
        return StudioResult<IReadOnlyList<WorkReleaseView>>.Ok(
            await ReleaseViews.ListAsync(releases, releaseStore, cancellationToken));
    }
}

/// <summary>
/// Editors can remove an inactive release. The cleanup worker removes its files.
/// </summary>
public sealed record DeleteReleaseCommand(string? Subject, string WorkspaceId, Guid WorkId, Guid ReleaseId)
    : IRequest<StudioOutcome>;

public sealed class DeleteReleaseCommandHandler(
    IStudioWorkStore store, IWorkReleaseStore releaseStore, Works.IDraftStore drafts, IWorkspaceMemberships memberships,
    IUnitOfWork unitOfWork, TimeProvider clock) : IRequestHandler<DeleteReleaseCommand, StudioOutcome>
{
    public async Task<StudioOutcome> Handle(DeleteReleaseCommand request, CancellationToken cancellationToken)
    {
        var work = await StudioViewers.FindAsync(store, memberships, request.Subject, request.WorkspaceId,
            request.WorkId, edit: true, cancellationToken);
        if (work is null)
            return StudioOutcome.NotFound;
        if (work.IsHidden)
            return StudioOutcome.Hidden;
        if (work.ActiveReleaseId == request.ReleaseId)
            return StudioOutcome.ActiveRelease;
        var release = await releaseStore.FindReleaseAsync(request.WorkId, request.ReleaseId, validatedOnly: false,
            edit: true, cancellationToken);
        if (release is null)
            return StudioOutcome.ReleaseNotFound;
        if (!release.IsValidated)
            return StudioOutcome.Ok;
        await using var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken);
        release.Invalidate();
        store.Touch(work, clock.GetUtcNow());
        if (!(await unitOfWork.SaveAsync(SaveConflict.Concurrency, cancellationToken)).IsSaved)
            return StudioOutcome.Conflict;
        // The write holds the title until commit. Check after any concurrent draft save has finished.
        // Roll back both the invalidation and the counter if this version is still the draft's base.
        if (await drafts.StartedFromAsync(request.WorkId, request.ReleaseId, cancellationToken))
            return StudioOutcome.DraftNeedsRelease;
        return (await transaction.CommitAsync(SaveConflict.None, cancellationToken)).IsSaved
            ? StudioOutcome.Ok : StudioOutcome.Conflict;
    }
}
