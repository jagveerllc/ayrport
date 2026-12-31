using System.Security.Cryptography;
using Ayrport.Application.Access;
using Ayrport.Domain.Media;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary>
/// <c>POST …/media</c>: a publisher's image upload. The header is checked here, in managed code, without
/// decoding a pixel; the source is stored and the item stays <see cref="WorkMediaStatus.Pending"/> until the
/// isolated processor has made its renditions. <see cref="Kind"/> is the wire name (<c>logo</c>,
/// <c>illustration</c> or <c>screenshot</c>).
/// </summary>
public sealed record UploadWorkMediaCommand(
    string? Subject, string WorkspaceId, Guid WorkId, string? Kind, string? AltText, string? Caption, byte[] Content,
    bool DraftOnly = false, Guid? PendingVersionId = null, Guid[]? AssetVersionIds = null)
    : IRequest<MediaResult<StudioMediaView>>;

public sealed class UploadWorkMediaCommandValidator : AbstractValidator<UploadWorkMediaCommand>
{
    public UploadWorkMediaCommandValidator()
    {
        RuleFor(x => x.Kind).Must(kind => WorkMediaKinds.TryParse(kind, out _))
            .WithMessage("kind must be logo, illustration or screenshot.");
        RuleFor(x => x.AltText).Must(MediaText.IsAltText).WithMessage(MediaText.AltTextRule);
        RuleFor(x => x.Caption).Must(MediaText.IsCaption).WithMessage(MediaText.CaptionRule);
        RuleFor(x => x.Caption).Must(string.IsNullOrWhiteSpace).When(x => x.Kind == "logo")
            .WithMessage("A logo has no caption.");
        RuleFor(x => x.Content).NotEmpty().WithMessage("Choose a graphic file.");
    }
}

public sealed class UploadWorkMediaCommandHandler(
    IWorkRepository works, IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements,
    IWorkMediaRepository media, IWorkMediaStorage storage, TimeProvider clock)
    : IRequestHandler<UploadWorkMediaCommand, MediaResult<StudioMediaView>>
{
    public async Task<MediaResult<StudioMediaView>> Handle(UploadWorkMediaCommand request,
        CancellationToken cancellationToken)
    {
        if (!storage.CanUpload)
            return MediaOutcome.Unavailable;
        var (access, _) = await StudioMediaAccess.EditableAsync(works, memberships, entitlements, clock,
            request.Subject, request.WorkspaceId, request.WorkId, request.DraftOnly, cancellationToken);
        if (access != MediaOutcome.Ok)
            return access;
        if (!MediaText.IsAltText(request.AltText))
            return new MediaResult<StudioMediaView>(MediaOutcome.Invalid, Message: MediaText.AltTextRule);

        WorkMediaKinds.TryParse(request.Kind, out var kind);
        var drawn = kind != WorkMediaKind.Logo;
        ImageHeader header;
        try
        {
            header = drawn && VectorGraphic.LooksLikeXml(request.Content)
                ? VectorGraphic.Read(request.Content).Header
                : ImageHeaderInspector.Inspect(request.Content, kind.Profile());
        }
        catch (MediaRejectedException rejected)
        {
            return new MediaResult<StudioMediaView>(MediaOutcome.Rejected, Code: rejected.Code,
                Message: drawn && rejected.Code == MediaRejectedException.Unsupported
                    ? "Upload an SVG, PNG, JPEG or WebP graphic." : rejected.Message);
        }

        // A cheap early answer when the slot is taken; AddPendingAsync decides under a lock.
        var existing = await media.ListAsync(request.WorkId, cancellationToken);
        if (kind == WorkMediaKind.Logo && existing.Any(m => m.Kind == WorkMediaKind.Logo && InFlight(m)))
            return MediaOutcome.UploadPending;
        if (kind != WorkMediaKind.Logo && existing.Count(m => m.Kind != WorkMediaKind.Logo &&
                m.Status != WorkMediaStatus.Failed) >= WorkMediaLimits.MaxGalleryImages)
            return MediaOutcome.LimitReached;

        var id = Guid.NewGuid();
        await storage.SaveSourceAsync(id, request.Content, cancellationToken);
        try
        {
            var (outcome, item) = await media.AddPendingAsync(new NewWorkMedia(id, request.WorkId, kind,
                request.AltText!.Trim(), MediaText.Caption(request.Caption), header, request.Content.LongLength,
                Convert.ToHexStringLower(SHA256.HashData(request.Content)), request.Subject!,
                clock.GetUtcNow(), request.PendingVersionId, request.WorkspaceId, request.AssetVersionIds),
                request.DraftOnly, cancellationToken);
            if (outcome == MediaAddOutcome.Added)
                return MediaResult<StudioMediaView>.Ok(WorkMediaViews.Studio(item!, request.WorkspaceId, false));
            await storage.DeleteAsync(id, CancellationToken.None);
            if (outcome == MediaAddOutcome.Hidden)
                return MediaOutcome.Hidden;
            if (outcome == MediaAddOutcome.NotFound)
                return MediaOutcome.NotFound;
            if (outcome == MediaAddOutcome.PublishRequired)
                return MediaOutcome.PublishRequired;
            return outcome == MediaAddOutcome.LimitReached ? MediaOutcome.LimitReached : MediaOutcome.UploadPending;
        }
        catch
        {
            await storage.DeleteAsync(id, CancellationToken.None);
            throw;
        }
    }

    private static bool InFlight(WorkMediaItem item) =>
        item.Status is WorkMediaStatus.Pending or WorkMediaStatus.Processing;
}
