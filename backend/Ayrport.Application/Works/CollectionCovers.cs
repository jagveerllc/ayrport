using System.Security.Cryptography;
using Ayrport.Application.Media;
using Ayrport.Domain.Media;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Works;

/// <summary>A picture that the owner uploaded for a collection, checked and ready.</summary>
public sealed record CollectionPicture(Guid Id, string AltText, IReadOnlyList<GameMediaRendition> Renditions);

/// <summary>The newest upload while it isn't the cover: waiting, being checked, or refused for <paramref name="ErrorCode"/>.</summary>
public sealed record CoverUpload(GameMediaStatus Status, string? ErrorCode = null);

/// <summary>The picture of a collection: the one its owner uploaded, or else of one of its works.</summary>
/// <param name="FullUrl">The same picture, as large as there is.</param>
/// <param name="Color">For a work's picture, what that work's page stands on. Null for none.</param>
public sealed record CollectionCover(string Url, string FullUrl, string Alt, bool Uploaded, string? Color = null)
{
    /// <summary>The upload, the chosen work's picture, or the first one of its works. Null when none of them has one.</summary>
    /// <param name="cards">The works that the viewer may open.</param>
    public static CollectionCover? Of(StoredCollection collection, IReadOnlyDictionary<Guid, WorkCard> cards)
    {
        if (collection.Picture is { } picture)
            return new(Address(collection.Id, picture.Id, "preview"), Address(collection.Id, picture.Id, "full"), picture.AltText, true);
        var chosen = collection.CoverId is { } id ? cards.GetValueOrDefault(id) : null;
        var work = chosen?.CoverUrl is not null ? chosen
            : collection.Entries.Select(e => cards.GetValueOrDefault(e.Id)).FirstOrDefault(card => card?.CoverUrl is not null);
        return work is null ? null : new(work.CoverUrl!, work.CoverUrl!, work.Alt ?? "", false, work.Color);
    }

    private static string Address(Guid collection, Guid picture, string rendition) =>
        $"/api/collections/{collection}/cover/{picture}/{rendition}";
}

/// <summary>An accepted upload, stored and waiting for the processor.</summary>
public sealed record NewCollectionCover(Guid Id, Guid CollectionId, string Owner, string AltText, ImageHeader Header,
    long Bytes, string Sha256, DateTimeOffset At);

/// <summary>The pictures that owners upload for their collections.</summary>
public interface ICollectionCoverStore
{
    /// <summary>
    /// Adds an upload in place of an earlier one that isn't the cover yet. The cover stays until this one is ready. Not found
    /// when the owner has no such collection.
    /// </summary>
    /// <param name="privateOnly">Refuse one that is shared.</param>
    Task<MediaOutcome> AddAsync(NewCollectionCover cover, bool privateOnly, CancellationToken ct = default);

    /// <summary>Takes every upload of the collection away. Its files go soon after.</summary>
    Task<MediaOutcome> RemoveAsync(Guid collectionId, string owner, bool privateOnly, DateTimeOffset at, CancellationToken ct = default);
}

/// <summary>
/// <c>PUT /api/collections/{id}/cover</c>: a picture for the owner's collection. As for a title's pictures, only its header is
/// read here; it becomes the cover when the isolated processor has made its renditions.
/// </summary>
/// <param name="AltText">What the picture shows, for people who can't see it. Empty when the title says it all.</param>
/// <param name="PrivateOnly">For a key that may not publish: it doesn't change a shared collection.</param>
public sealed record UploadCollectionCoverCommand(string? Subject, Guid Id, string? AltText, byte[] Content,
    bool PrivateOnly = false) : IRequest<MediaResult<CoverUpload>>;

public sealed class UploadCollectionCoverCommandValidator : AbstractValidator<UploadCollectionCoverCommand>
{
    public UploadCollectionCoverCommandValidator()
    {
        RuleFor(x => x.AltText).Must(text => string.IsNullOrWhiteSpace(text) || MediaText.IsAltText(text))
            .WithMessage($"A description has at most {GameMediaLimits.MaxAltText} characters, without control characters.");
        RuleFor(x => x.Content).NotEmpty().WithMessage("Choose a picture.");
    }
}

public sealed class UploadCollectionCoverCommandHandler(ICollectionStore collections, ICollectionCoverStore covers,
    IGameMediaStorage storage, TimeProvider clock) : IRequestHandler<UploadCollectionCoverCommand, MediaResult<CoverUpload>>
{
    public async Task<MediaResult<CoverUpload>> Handle(UploadCollectionCoverCommand request, CancellationToken cancellationToken)
    {
        if (!storage.CanUpload) return MediaOutcome.Unavailable;
        // Before anything is stored. AddAsync decides under a lock.
        if (request.Subject is not { } owner || await collections.FindOwnAsync(request.Id, owner, cancellationToken) is not { } own)
            return MediaOutcome.NotFound;
        if (request.PrivateOnly && own.Visibility != CollectionVisibility.Private) return MediaOutcome.PublishRequired;

        ImageHeader header;
        try { header = ImageHeaderInspector.Inspect(request.Content, GameMediaKind.Cover.Profile()); }
        catch (MediaRejectedException rejected)
        {
            return new MediaResult<CoverUpload>(MediaOutcome.Rejected, Code: rejected.Code, Message: rejected.Message);
        }
        var id = Guid.NewGuid();
        await storage.SaveSourceAsync(id, request.Content, cancellationToken);
        var outcome = MediaOutcome.NotFound;
        try
        {
            outcome = await covers.AddAsync(new NewCollectionCover(id, request.Id, owner, request.AltText?.Trim() ?? "", header,
                request.Content.LongLength, Convert.ToHexStringLower(SHA256.HashData(request.Content)), clock.GetUtcNow()),
                request.PrivateOnly, cancellationToken);
        }
        finally
        {
            if (outcome != MediaOutcome.Ok) await storage.DeleteAsync(id, CancellationToken.None);
        }
        return outcome == MediaOutcome.Ok ? MediaResult<CoverUpload>.Ok(new(GameMediaStatus.Pending)) : outcome;
    }
}

/// <summary><c>DELETE /api/collections/{id}/cover</c>: back to the picture of one of its works. Idempotent.</summary>
public sealed record RemoveCollectionCoverCommand(string? Subject, Guid Id, bool PrivateOnly = false) : IRequest<MediaOutcome>;

public sealed class RemoveCollectionCoverCommandHandler(ICollectionCoverStore covers, TimeProvider clock)
    : IRequestHandler<RemoveCollectionCoverCommand, MediaOutcome>
{
    public async Task<MediaOutcome> Handle(RemoveCollectionCoverCommand request, CancellationToken cancellationToken) =>
        request.Subject is { } owner
            ? await covers.RemoveAsync(request.Id, owner, request.PrivateOnly, clock.GetUtcNow(), cancellationToken)
            : MediaOutcome.NotFound;
}

/// <summary>
/// <c>GET /api/collections/{id}/cover/{pictureId}/{rendition}</c>: for whoever may open the collection. Only a public
/// collection's picture may stay in shared caches.
/// </summary>
public sealed record ReadCollectionCoverQuery(string? Viewer, Guid Id, Guid PictureId, string Rendition)
    : IRequest<MediaResult<MediaReadGrant>>;

public sealed class ReadCollectionCoverQueryHandler(ICollectionStore collections, IGameMediaStorage storage)
    : IRequestHandler<ReadCollectionCoverQuery, MediaResult<MediaReadGrant>>
{
    public async Task<MediaResult<MediaReadGrant>> Handle(ReadCollectionCoverQuery request, CancellationToken cancellationToken)
    {
        if (await collections.FindVisibleAsync(request.Id, request.Viewer, cancellationToken) is not { Picture: { } picture } found ||
            picture.Id != request.PictureId || picture.Renditions.FirstOrDefault(r => r.Name == request.Rendition) is not { } rendition)
            return MediaOutcome.NotFound;
        if (!storage.CanRead) return MediaOutcome.Unavailable;
        // Somebody whose profile is hidden still sees their own public collection, and visitors don't.
        var shared = found.Visibility == CollectionVisibility.Public &&
            (request.Viewer is null || await collections.FindVisibleAsync(request.Id, null, cancellationToken) is not null);
        return MediaResult<MediaReadGrant>.Ok(new(picture.Id, rendition, shared, shared ? GameMediaAccess.PublicMaxAgeSeconds : 0));
    }
}
