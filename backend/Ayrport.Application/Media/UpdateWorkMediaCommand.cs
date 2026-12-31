using Ayrport.Application.Access;
using Ayrport.Domain.Media;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary>
/// <c>PATCH …/media/{mediaId}</c>: alt text, caption and, for a gallery image, whether it is an illustration
/// or a screenshot. A change to a ready image is a change to the work's metadata.
/// </summary>
public sealed record UpdateWorkMediaCommand(
    string? Subject, string WorkspaceId, Guid WorkId, Guid MediaId, string? AltText, string? Caption, string? Kind,
    bool DraftOnly = false)
    : IRequest<MediaResult<StudioMediaView>>;

public sealed class UpdateWorkMediaCommandValidator : AbstractValidator<UpdateWorkMediaCommand>
{
    public UpdateWorkMediaCommandValidator()
    {
        RuleFor(x => x.AltText).Must(MediaText.IsAltText).WithMessage(MediaText.AltTextRule);
        RuleFor(x => x.Caption).Must(MediaText.IsCaption).WithMessage(MediaText.CaptionRule);
        RuleFor(x => x.Kind).Must(kind => kind is null or "illustration" or "screenshot")
            .WithMessage("kind must be illustration or screenshot.");
    }
}

public sealed class UpdateWorkMediaCommandHandler(
    IWorkRepository works, IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements,
    IWorkMediaRepository media, TimeProvider clock)
    : IRequestHandler<UpdateWorkMediaCommand, MediaResult<StudioMediaView>>
{
    public async Task<MediaResult<StudioMediaView>> Handle(UpdateWorkMediaCommand request,
        CancellationToken cancellationToken)
    {
        var (access, work) = await StudioMediaAccess.EditableAsync(works, memberships, entitlements, clock,
            request.Subject, request.WorkspaceId, request.WorkId, request.DraftOnly, cancellationToken);
        if (access != MediaOutcome.Ok)
            return access;
        var item = await media.GetAsync(request.WorkId, request.MediaId, cancellationToken);
        if (item is null or { Kind: WorkMediaKind.Cover })
            return MediaOutcome.NotFound;
        var caption = MediaText.Caption(request.Caption);
        if (item.Kind == WorkMediaKind.Logo && (request.Kind is not null || caption is not null))
            return new MediaResult<StudioMediaView>(MediaOutcome.Invalid,
                Message: "A logo has no caption and stays a logo.");
        var kind = item.Kind;
        if (request.Kind is not null)
            WorkMediaKinds.TryParse(request.Kind, out kind);

        var (outcome, updated) = await media.UpdateAsync(request.WorkId, request.MediaId, kind,
            request.AltText!.Trim(), caption, clock.GetUtcNow(), request.DraftOnly, cancellationToken);
        return outcome switch
        {
            MediaChangeOutcome.NotFound => MediaOutcome.NotFound,
            MediaChangeOutcome.Hidden => MediaOutcome.Hidden,
            MediaChangeOutcome.PublishRequired => MediaOutcome.PublishRequired,
            MediaChangeOutcome.Conflict => MediaOutcome.Conflict,
            _ => MediaResult<StudioMediaView>.Ok(WorkMediaViews.Studio(updated!, request.WorkspaceId,
                work!.Access.IsHidden))
        };
    }
}
