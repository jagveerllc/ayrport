using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Publishing;

/// <summary>Takes a work down for good (Infrastructure's <c>WorkRetirement</c>).</summary>
public interface IWorkRetirement
{
    /// <summary>
    /// Retires the work in one transaction: offline and private, with what its publisher wrote, its releases, images
    /// and recordings, uploads in flight (<c>work-retired</c>), shares, invitations, launches and rooms gone. Players'
    /// saves, scores and preferences stay theirs, and its slug stays taken once it was published. False when it was
    /// already retired.
    /// </summary>
    Task<bool> RetireAsync(Guid workId, DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>How a work deletion ended; the endpoint maps each to its problem.</summary>
public enum WorkDeletionOutcome { Deleted, NotFound, RoleNotAllowed, Hidden, ConfirmationMismatch }

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/works/{workId}/delete</c>: an Owner or Admin of the work's workspace deletes
/// it, confirming with its slug (<see cref="IWorkRetirement"/>). It needs no publishing right, so a workspace whose
/// plan ended can still take its works down. A title that a moderator hid stays, for an appeal. A
/// retired work is not found, so it counts against no limit and lists nowhere.
/// </summary>
public sealed record DeleteWorkCommand(string? Subject, string WorkspaceId, Guid WorkId, string? Confirm)
    : IRequest<WorkDeletionOutcome>;

public sealed class DeleteWorkCommandHandler(
    IWorkspaceMemberships memberships, IStudioWorkStore works, IWorkRetirement retirement, TimeProvider clock,
    CreatorMarket? market = null)
    : IRequestHandler<DeleteWorkCommand, WorkDeletionOutcome>
{
    public async Task<WorkDeletionOutcome> Handle(DeleteWorkCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is not { } subject)
            return WorkDeletionOutcome.NotFound;
        // A Viewer doesn't see the studio's works, so not this one either.
        var membership = await memberships.GetAsync(request.WorkspaceId, subject, cancellationToken);
        if (membership is null or { Role: WorkspaceRole.Viewer })
            return WorkDeletionOutcome.NotFound;
        var work = await works.FindAsync(request.WorkId, edit: false, cancellationToken);
        if (work is null || !string.Equals(work.WorkspaceId, request.WorkspaceId, StringComparison.Ordinal))
            return WorkDeletionOutcome.NotFound;
        if (membership.Role is not (WorkspaceRole.Owner or WorkspaceRole.Admin))
            return WorkDeletionOutcome.RoleNotAllowed;
        if (work.IsHidden)
            return WorkDeletionOutcome.Hidden;
        if (!string.Equals(request.Confirm?.Trim(), work.Slug, StringComparison.Ordinal))
            return WorkDeletionOutcome.ConfirmationMismatch;
        if (!await retirement.RetireAsync(work.Id, clock.GetUtcNow(), cancellationToken))
            return WorkDeletionOutcome.NotFound;
        if (work.CreatorProduct is not null && market is not null) await market.FlushAsync(work.Id, cancellationToken);
        return WorkDeletionOutcome.Deleted;
    }
}
