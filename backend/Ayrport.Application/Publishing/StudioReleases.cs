using System.Data;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Publishing;

/// <summary>A version of a title for its editors.</summary>
/// <param name="Bytes">What its files weigh together, as players get them.</param>
/// <param name="PackageBytes">The size of its file, without a source part.</param>
/// <param name="Source">Its uploaded file is kept, because it has a source part.</param>
public sealed record WorkReleaseView(Guid Id, DateTimeOffset CreatedAt, string Version, string Fingerprint, string Sha256, long Bytes,
    long PackageBytes, bool Source, string Title, string Description, string? Date, string? Changes, ContentRating Content, JsonElement File);

internal static class ReleaseViews
{
    public static async Task<IReadOnlyList<WorkReleaseView>> ListAsync(
        IReadOnlyList<IEditableRelease> releases, IWorkReleaseStore store, CancellationToken ct)
    {
        var sizes = await store.ReleaseSizesAsync(releases.Select(r => r.Id).ToList(), ct);
        return [.. from release in releases
            where release.Contents is not null
            let contents = release.Contents
            select new WorkReleaseView(release.Id, release.CreatedAt, release.Version, release.Fingerprint, release.Sha256,
                sizes.GetValueOrDefault(release.Id), release.PackageBytes, release.SourceBytes > 0, contents.Title,
                contents.Description, contents.Date, contents.Changes, contents.Content,
                WorkFileView.Of(release.WorkId, new(release.Id, contents, release.Fingerprint, release.PackageBytes)))];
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

    /// <summary>
    /// The version that a page of the title's editors is about: the one they chose, so that they can try it before anybody else
    /// gets it. Without a choice the active one, or the newest while none is.
    /// </summary>
    public static async Task<IEditableRelease?> VersionAsync(IWorkReleaseStore releases, IEditableWork work, Guid? chosen,
        CancellationToken ct) =>
        (chosen ?? work.ActiveReleaseId) is { } id
            ? await releases.FindReleaseAsync(work.Id, id, validatedOnly: true, edit: false, ct)
            : (await releases.ListValidatedReleasesAsync(work.Id, ct, limit: 1)).SingleOrDefault();
}

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/works/{workId}/releases</c>: the work's validated releases, newest first,
/// with their sizes and what changed in them.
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

/// <summary>What is in a version: its contents list without the list of its files, and its files.</summary>
public sealed record StoredVersion(Guid Id, JsonElement List, IReadOnlyList<ReleaseFile> Files);

/// <summary>A version for its editors to go on from. Null for the newest one.</summary>
public sealed record ReadVersionQuery(string? Subject, string WorkspaceId, Guid WorkId, Guid? ReleaseId = null)
    : IRequest<StudioResult<StoredVersion>>;

public sealed class ReadVersionQueryHandler(IStudioWorkStore store, IWorkReleaseStore releaseStore, IWorkspaceMemberships memberships)
    : IRequestHandler<ReadVersionQuery, StudioResult<StoredVersion>>
{
    public async Task<StudioResult<StoredVersion>> Handle(ReadVersionQuery request, CancellationToken cancellationToken) =>
        await StudioViewers.FindAsync(store, memberships, request.Subject, request.WorkspaceId, request.WorkId, edit: false,
            cancellationToken) is null ? StudioOutcome.NotFound
            : await releaseStore.ReadAsync(request.WorkId, request.ReleaseId, cancellationToken) is { } version
                ? StudioResult<StoredVersion>.Ok(version) : StudioOutcome.ReleaseNotFound;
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
