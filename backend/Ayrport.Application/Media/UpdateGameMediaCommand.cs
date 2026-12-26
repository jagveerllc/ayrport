using Ayrport.Application.Access;
using Ayrport.Domain.Media;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary>
/// <c>PATCH …/media/{mediaId}</c>: alt text, caption and, for a gallery image, whether it is an illustration
/// or a screenshot. A change to a ready image is a change to the game's metadata.
/// </summary>
public sealed record UpdateGameMediaCommand(
    string? Subject, string WorkspaceId, Guid GameId, Guid MediaId, string? AltText, string? Caption, string? Kind,
    bool DraftOnly = false)
    : IRequest<MediaResult<StudioMediaView>>;

public sealed class UpdateGameMediaCommandValidator : AbstractValidator<UpdateGameMediaCommand>
{
    public UpdateGameMediaCommandValidator()
    {
        RuleFor(x => x.AltText).Must(MediaText.IsAltText).WithMessage(MediaText.AltTextRule);
        RuleFor(x => x.Caption).Must(MediaText.IsCaption).WithMessage(MediaText.CaptionRule);
        RuleFor(x => x.Kind).Must(kind => kind is null or "illustration" or "screenshot")
            .WithMessage("kind must be illustration or screenshot.");
    }
}

public sealed class UpdateGameMediaCommandHandler(
    IGameRepository games, IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements,
    IGameMediaRepository media, TimeProvider clock, Publishing.StoryOptions? stories = null)
    : IRequestHandler<UpdateGameMediaCommand, MediaResult<StudioMediaView>>
{
    public async Task<MediaResult<StudioMediaView>> Handle(UpdateGameMediaCommand request,
        CancellationToken cancellationToken)
    {
        var (access, game) = await StudioMediaAccess.EditableAsync(games, memberships, entitlements, clock,
            request.Subject, request.WorkspaceId, request.GameId, request.DraftOnly, stories, cancellationToken);
        if (access != MediaOutcome.Ok)
            return access;
        var item = await media.GetAsync(request.GameId, request.MediaId, cancellationToken);
        if (item is null)
            return MediaOutcome.NotFound;
        var caption = MediaText.Caption(request.Caption);
        if (item.Kind == GameMediaKind.Logo && (request.Kind is not null || caption is not null))
            return new MediaResult<StudioMediaView>(MediaOutcome.Invalid,
                Message: "A logo has no caption and stays a logo.");
        var kind = item.Kind;
        if (request.Kind is not null)
            GameMediaKinds.TryParse(request.Kind, out kind);

        var (outcome, updated) = await media.UpdateAsync(request.GameId, request.MediaId, kind,
            request.AltText!.Trim(), caption, clock.GetUtcNow(), request.DraftOnly, cancellationToken);
        return outcome switch
        {
            MediaChangeOutcome.NotFound => MediaOutcome.NotFound,
            MediaChangeOutcome.Hidden => MediaOutcome.Hidden,
            MediaChangeOutcome.PublishRequired => MediaOutcome.PublishRequired,
            MediaChangeOutcome.Conflict => MediaOutcome.Conflict,
            _ => MediaResult<StudioMediaView>.Ok(GameMediaViews.Studio(updated!, request.WorkspaceId,
                game!.Access.IsHidden))
        };
    }
}
