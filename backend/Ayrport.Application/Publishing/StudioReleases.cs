using System.Data;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Publishing;

public sealed record GameReleaseView(Guid Id, DateTimeOffset CreatedAt, string Sha256, long Bytes,
    string? Version = null, string? Notes = null, ArtifactProfile? Artifact = null);

internal static class ReleaseViews
{
    public static async Task<IReadOnlyList<GameReleaseView>> ListAsync(
        IReadOnlyList<IEditableRelease> releases, IGameReleaseStore store, CancellationToken ct)
    {
        var sizes = await store.ReleaseSizesAsync(releases.Select(r => r.Id).ToList(), ct);
        return releases.Select(release => new GameReleaseView(release.Id, release.CreatedAt, release.Sha256,
            sizes.GetValueOrDefault(release.Id), release.Version, release.Notes, ArtifactProfile.Read(release.ArtifactJson))).ToList();
    }
}

internal static class StudioViewers
{
    /// <summary>The game exists, belongs to the path's workspace, and the caller edits there (not a Viewer).</summary>
    public static async Task<IEditableGame?> FindAsync(IStudioGameStore store, IWorkspaceMemberships memberships,
        string? subject, string workspaceId, Guid gameId, bool edit, CancellationToken ct)
    {
        var game = await store.FindAsync(gameId, edit, ct);
        return game is not null && game.WorkspaceId == workspaceId &&
            await StudioAccess.IsEditorAsync(memberships, workspaceId, subject, ct) ? game : null;
    }
}

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/games/{gameId}/releases</c>: the game's validated releases, newest first,
/// with sizes, version labels and notes.
/// </summary>
public sealed record ListReleasesQuery(string? Subject, string WorkspaceId, Guid GameId,
    int Offset = 0, int Limit = int.MaxValue)
    : IRequest<StudioResult<IReadOnlyList<GameReleaseView>>>;

public sealed class ListReleasesQueryHandler(
    IStudioGameStore store, IGameReleaseStore releaseStore, IWorkspaceMemberships memberships)
    : IRequestHandler<ListReleasesQuery, StudioResult<IReadOnlyList<GameReleaseView>>>
{
    public async Task<StudioResult<IReadOnlyList<GameReleaseView>>> Handle(ListReleasesQuery request,
        CancellationToken cancellationToken)
    {
        var game = await StudioViewers.FindAsync(store, memberships, request.Subject, request.WorkspaceId,
            request.GameId, edit: false, cancellationToken);
        if (game is null)
            return StudioOutcome.NotFound;
        var releases = await releaseStore.ListValidatedReleasesAsync(request.GameId, cancellationToken,
            request.Offset, request.Limit);
        return StudioResult<IReadOnlyList<GameReleaseView>>.Ok(
            await ReleaseViews.ListAsync(releases, releaseStore, cancellationToken));
    }
}

/// <summary>
/// Editors can remove an inactive release. The cleanup worker removes its files.
/// </summary>
public sealed record DeleteReleaseCommand(string? Subject, string WorkspaceId, Guid GameId, Guid ReleaseId)
    : IRequest<StudioOutcome>;

public sealed class DeleteReleaseCommandHandler(
    IStudioGameStore store, IGameReleaseStore releaseStore, Works.IDraftStore drafts, IWorkspaceMemberships memberships,
    IUnitOfWork unitOfWork, TimeProvider clock) : IRequestHandler<DeleteReleaseCommand, StudioOutcome>
{
    public async Task<StudioOutcome> Handle(DeleteReleaseCommand request, CancellationToken cancellationToken)
    {
        var game = await StudioViewers.FindAsync(store, memberships, request.Subject, request.WorkspaceId,
            request.GameId, edit: true, cancellationToken);
        if (game is null)
            return StudioOutcome.NotFound;
        if (game.IsHidden)
            return StudioOutcome.Hidden;
        if (game.ActiveReleaseId == request.ReleaseId)
            return StudioOutcome.ActiveRelease;
        var release = await releaseStore.FindReleaseAsync(request.GameId, request.ReleaseId, validatedOnly: false,
            edit: true, cancellationToken);
        if (release is null)
            return StudioOutcome.ReleaseNotFound;
        if (!release.IsValidated)
            return StudioOutcome.Ok;
        await using var transaction = game.Kind == PublicationKinds.Story
            ? await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken) : null;
        release.Invalidate();
        store.Touch(game, clock.GetUtcNow());
        if (!(await unitOfWork.SaveAsync(SaveConflict.Concurrency, cancellationToken)).IsSaved)
            return StudioOutcome.Conflict;
        if (transaction is not null)
        {
            // The write holds the title until commit. Check now, after any concurrent draft save has finished.
            // Roll back both the invalidation and the counter if a draft still takes files from this version.
            if (await drafts.StartedFromAsync(request.GameId, request.ReleaseId, cancellationToken))
                return StudioOutcome.DraftNeedsRelease;
            await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        }
        return StudioOutcome.Ok;
    }
}
