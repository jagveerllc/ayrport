using System.Security.Cryptography;
using Ayrport.Application.Access;
using Ayrport.Domain.Media;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Media;

/// <summary>
/// <c>POST …/media</c>: a publisher's image upload. The header is checked here, in managed code, without
/// decoding a pixel; the source is stored and the item stays <see cref="GameMediaStatus.Pending"/> until the
/// isolated processor has made its renditions. <see cref="Kind"/> is the wire name (<c>logo</c>,
/// <c>illustration</c> or <c>screenshot</c>).
/// </summary>
public sealed record UploadGameMediaCommand(
    string? Subject, string WorkspaceId, Guid GameId, string? Kind, string? AltText, string? Caption, byte[] Content,
    bool DraftOnly = false, Guid? PendingWorkId = null, Guid[]? AssetVersionIds = null)
    : IRequest<MediaResult<StudioMediaView>>;

public sealed class UploadGameMediaCommandValidator : AbstractValidator<UploadGameMediaCommand>
{
    public UploadGameMediaCommandValidator()
    {
        RuleFor(x => x.Kind).Must(kind => GameMediaKinds.TryParse(kind, out _))
            .WithMessage("kind must be logo, illustration or screenshot.");
        // The handler asks for it, unless a version of the work does.
        RuleFor(x => x.AltText).Must(text => string.IsNullOrWhiteSpace(text) || MediaText.IsAltText(text))
            .WithMessage(MediaText.AltTextRule);
        RuleFor(x => x.Caption).Must(MediaText.IsCaption).WithMessage(MediaText.CaptionRule);
        RuleFor(x => x.Caption).Must(string.IsNullOrWhiteSpace).When(x => x.Kind == "logo")
            .WithMessage("A logo has no caption.");
        RuleFor(x => x.Content).NotEmpty().WithMessage("Choose a graphic file.");
    }
}

public sealed class UploadGameMediaCommandHandler(
    IGameRepository games, IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements,
    IGameMediaRepository media, IGameMediaStorage storage, TimeProvider clock, Publishing.StoryOptions? stories = null)
    : IRequestHandler<UploadGameMediaCommand, MediaResult<StudioMediaView>>
{
    public async Task<MediaResult<StudioMediaView>> Handle(UploadGameMediaCommand request,
        CancellationToken cancellationToken)
    {
        if (!storage.CanUpload)
            return MediaOutcome.Unavailable;
        var (access, game) = await StudioMediaAccess.EditableAsync(games, memberships, entitlements, clock,
            request.Subject, request.WorkspaceId, request.GameId, request.DraftOnly, stories, cancellationToken);
        if (access != MediaOutcome.Ok)
            return access;
        GameMediaKinds.TryParse(request.Kind, out var kind);
        if (game?.Kind == Publishing.PublicationKinds.Poem ||
            game is not null && Publishing.PublicationKinds.IsNative(game.Kind) && kind == GameMediaKind.Logo)
            return MediaOutcome.NotFound;
        // A graphic can be described after it is here: its first version can't be saved without that.
        if (string.IsNullOrWhiteSpace(request.AltText) && (game is null || !Publishing.PublicationKinds.IsNative(game.Kind)))
            return new MediaResult<StudioMediaView>(MediaOutcome.Invalid, Message: MediaText.AltTextRule);

        // A logo is cut to a square, and a track's cover goes to players of music that take no SVG.
        var drawn = kind != GameMediaKind.Logo && game?.Kind != Publishing.PublicationKinds.Track;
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
        var existing = await media.ListAsync(request.GameId, cancellationToken);
        if (kind == GameMediaKind.Logo && existing.Any(m => m.Kind == GameMediaKind.Logo && InFlight(m)))
            return MediaOutcome.UploadPending;
        if (kind != GameMediaKind.Logo && existing.Count(m => m.Kind != GameMediaKind.Logo &&
                m.Status != GameMediaStatus.Failed) >= GameMediaLimits.MaxUploads(game?.Kind))
            return MediaOutcome.LimitReached;

        var id = Guid.NewGuid();
        await storage.SaveSourceAsync(id, request.Content, cancellationToken);
        try
        {
            var (outcome, item) = await media.AddPendingAsync(new NewGameMedia(id, request.GameId, kind,
                request.AltText?.Trim() ?? "", MediaText.Caption(request.Caption), header, request.Content.LongLength,
                Convert.ToHexStringLower(SHA256.HashData(request.Content)), request.Subject!,
                clock.GetUtcNow(), request.PendingWorkId, request.WorkspaceId, request.AssetVersionIds),
                request.DraftOnly, cancellationToken);
            if (outcome == MediaAddOutcome.Added)
                return MediaResult<StudioMediaView>.Ok(GameMediaViews.Studio(item!, request.WorkspaceId, false));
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

    private static bool InFlight(GameMediaItem item) =>
        item.Status is GameMediaStatus.Pending or GameMediaStatus.Processing;
}
