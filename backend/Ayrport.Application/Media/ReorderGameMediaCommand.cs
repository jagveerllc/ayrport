using Ayrport.Application.Access;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary>
/// <c>PUT …/media/order</c>: the gallery's order, naming every gallery item that isn't deleted exactly once.
/// A new order of ready images is a change to the game's metadata.
/// </summary>
public sealed record ReorderGameMediaCommand(
    string? Subject, string WorkspaceId, Guid GameId, IReadOnlyList<Guid>? MediaIds, bool DraftOnly = false)
    : IRequest<MediaResult<StudioMediaListView>>;

public sealed class ReorderGameMediaCommandValidator : AbstractValidator<ReorderGameMediaCommand>
{
    public ReorderGameMediaCommandValidator()
    {
        RuleFor(x => x.MediaIds).NotNull().WithMessage("mediaIds is required.");
        RuleFor(x => x.MediaIds!.Count).LessThanOrEqualTo(100).When(x => x.MediaIds is not null)
            .WithMessage("mediaIds names at most 100 files.");
        RuleFor(x => x.MediaIds).Must(ids => ids!.All(id => id != Guid.Empty) && ids!.Distinct().Count() == ids!.Count)
            .When(x => x.MediaIds is not null).WithMessage("mediaIds must name each image once.");
    }
}

public sealed class ReorderGameMediaCommandHandler(
    IGameRepository games, IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements,
    IGameMediaRepository media, TimeProvider clock, Publishing.StoryOptions? stories = null)
    : IRequestHandler<ReorderGameMediaCommand, MediaResult<StudioMediaListView>>
{
    public async Task<MediaResult<StudioMediaListView>> Handle(ReorderGameMediaCommand request,
        CancellationToken cancellationToken)
    {
        var (access, game) = await StudioMediaAccess.EditableAsync(games, memberships, entitlements, clock,
            request.Subject, request.WorkspaceId, request.GameId, request.DraftOnly, stories, cancellationToken);
        if (access != MediaOutcome.Ok)
            return access;
        var outcome = await media.ReorderAsync(request.GameId, request.MediaIds!, clock.GetUtcNow(),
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
        var items = await media.ListAsync(request.GameId, cancellationToken);
        return MediaResult<StudioMediaListView>.Ok(new(
            items.Select(item => GameMediaViews.Studio(item, request.WorkspaceId, game!.Access.IsHidden))
                .ToList(),
            MediaLimitsView.Current));
    }
}
