using Ayrport.Application.Access;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary>
/// <c>PUT …/media/order</c>: the order of the gallery after the cover, naming every item of it that isn't deleted exactly once.
/// A new order of ready images is a change to the work's metadata.
/// </summary>
public sealed record ReorderWorkMediaCommand(
    string? Subject, string WorkspaceId, Guid WorkId, IReadOnlyList<Guid>? MediaIds, bool DraftOnly = false)
    : IRequest<MediaResult<StudioMediaListView>>;

public sealed class ReorderWorkMediaCommandValidator : AbstractValidator<ReorderWorkMediaCommand>
{
    public ReorderWorkMediaCommandValidator()
    {
        RuleFor(x => x.MediaIds).NotNull().WithMessage("mediaIds is required.");
        RuleFor(x => x.MediaIds!.Count).LessThanOrEqualTo(100).When(x => x.MediaIds is not null)
            .WithMessage("mediaIds names at most 100 files.");
        RuleFor(x => x.MediaIds).Must(ids => ids!.All(id => id != Guid.Empty) && ids!.Distinct().Count() == ids!.Count)
            .When(x => x.MediaIds is not null).WithMessage("mediaIds must name each image once.");
    }
}

public sealed class ReorderWorkMediaCommandHandler(
    IWorkRepository works, IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements,
    IWorkMediaRepository media, TimeProvider clock)
    : IRequestHandler<ReorderWorkMediaCommand, MediaResult<StudioMediaListView>>
{
    public async Task<MediaResult<StudioMediaListView>> Handle(ReorderWorkMediaCommand request,
        CancellationToken cancellationToken)
    {
        var (access, work) = await StudioMediaAccess.EditableAsync(works, memberships, entitlements, clock,
            request.Subject, request.WorkspaceId, request.WorkId, request.DraftOnly, cancellationToken);
        if (access != MediaOutcome.Ok)
            return access;
        var outcome = await media.ReorderAsync(request.WorkId, request.MediaIds!, clock.GetUtcNow(),
            request.DraftOnly, cancellationToken);
        if (outcome == MediaChangeOutcome.NotFound)
            return MediaOutcome.NotFound;
        if (outcome == MediaChangeOutcome.Hidden)
            return MediaOutcome.Hidden;
        if (outcome == MediaChangeOutcome.PublishRequired)
            return MediaOutcome.PublishRequired;
        if (outcome == MediaChangeOutcome.InvalidOrder)
            return MediaOutcome.InvalidOrder;
        if (outcome == MediaChangeOutcome.Conflict)
            return MediaOutcome.Conflict;
        var items = await media.ListAsync(request.WorkId, cancellationToken);
        return MediaResult<StudioMediaListView>.Ok(new(
            items.Select(item => WorkMediaViews.Studio(item, request.WorkspaceId, work!.Access.IsHidden))
                .ToList(),
            MediaLimitsView.Current));
    }
}
