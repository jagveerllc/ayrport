using System.Text.Json.Serialization;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;

namespace Ayrport.Application.Works;

/// <summary>
/// Which edition a reader asks for: the active one, or the release they name. <see cref="Preview"/> is an editor's look at
/// one that isn't published.
/// </summary>
public sealed record WorkRequest(string? Subject, Guid GameId, bool Preview, string? ReleaseId);

public enum WorkReadOutcome { Ok, NotFound, TitleOffline, DownloadLimit, VisitorDownloadLimit }

public static class WorkReadOutcomes
{
    /// <summary>Why nothing is sent when there is no room for it.</summary>
    public static WorkReadOutcome Refusal(this DownloadRoom room) =>
        room == DownloadRoom.VisitorSpent ? WorkReadOutcome.VisitorDownloadLimit : WorkReadOutcome.DownloadLimit;
}

/// <param name="Edition">For someone who has to buy it first, only what its page shows them (<see cref="NativeEdition.Unbought"/>).</param>
/// <param name="Files">How many images the whole edition has.</param>
/// <param name="Locked">This person hasn't bought it, so its cover and its sample are all that may be sent of it.</param>
public sealed record OpenWork(GameDetails Game, Guid ReleaseId, NativeEdition Edition, int Files, bool Locked, int? DeliveryLimitMb)
{
    // A creator's set has a free first graphic. Any other cover of a paid title only has a reduced preview.
    public bool PreviewOnly { get; init; }
}

public sealed record WorkReadResult<T>(WorkReadOutcome Outcome, T? Value = default) where T : class
{
    public static implicit operator WorkReadResult<T>(WorkReadOutcome outcome) => new(outcome);
}

/// <summary>
/// Decides every read of a poem, graphic or track: its document, an image, a download, a byte range. A paid one that this
/// person hasn't bought is <see cref="OpenWork.Locked"/>.
/// </summary>
public sealed class WorkReader(GameReadService reads, IEditionStore editions, CatalogOptions catalog)
{
    public async Task<WorkReadResult<OpenWork>> OpenAsync(WorkRequest request, CancellationToken ct,
        OfferWanted offer = OfferWanted.None)
    {
        Guid? releaseId = null;
        if (request.ReleaseId is { } named)
        {
            if (!Guid.TryParse(named, out var id)) return WorkReadOutcome.NotFound;
            releaseId = id;
        }
        var read = await reads.ReadToPlayAsync(request.GameId, request.Subject, request.Preview, ct, offer: offer);
        if ((read.Game ?? read.Unbought) is not { } game || !PublicationKinds.IsNative(game.Kind) || !catalog.Enabled(game.Kind))
            return read.Decision switch
            {
                AccessDecision.DownloadLimit => WorkReadOutcome.DownloadLimit,
                AccessDecision.TitleOffline => WorkReadOutcome.TitleOffline,
                _ => WorkReadOutcome.NotFound
            };
        var (locked, byCreator) = (read.Game is null, game.Binding?.Sale == true);
        return await editions.FindAsync(request.GameId, releaseId, request.Preview, ct) is { } stored &&
            NativeEdition.Read(stored.Json) is { } edition
            ? new WorkReadResult<OpenWork>(WorkReadOutcome.Ok, new OpenWork(game, stored.ReleaseId,
                locked ? edition.Unbought(byCreator) : edition, edition.Images.Length, locked, read.Entitlement?.DeliveryLimitMb)
            {
                PreviewOnly = locked && !(byCreator && edition.FreeGraphic)
            })
            : WorkReadOutcome.NotFound;
    }
}

public sealed record WorkImageView(Guid Id, string AltText, string? Caption, string PreviewUrl, string FullUrl,
    string MediaType, bool Animated);

/// <summary>A work's page: its details, the edition and the addresses of its media.</summary>
/// <param name="FileCount">How many files a graphics post has. <paramref name="Images"/> has only the cover until it is bought.</param>
/// <param name="Purchase">What it costs and where to buy it, for someone who has to before they get the rest.</param>
public sealed record WorkView(Guid Id, string Slug, string Title, string Description, string Kind, ProfileSummary? Maker,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string> Labels, WorkMetadata Work, IReadOnlyList<string> Tags,
    string ContentNotes, Guid ReleaseId, NativeEdition Edition, IReadOnlyList<WorkImageView> Images, string? ClipUrl, string? AudioUrl,
    string? SupportUrl, string? Color, int? FileCount, PartForSale? Purchase, PartForSale? Tip = null, string? RemixCredit = null);

/// <summary><c>GET /api/works/{gameId}</c>: the page as JSON, counted as a download of the workspace's.</summary>
public sealed record GetWorkQuery(WorkRequest Work) : IRequest<WorkReadResult<byte[]>>;

public sealed class GetWorkQueryHandler(WorkReader reader, IDeliveryMeter meter)
    : IRequestHandler<GetWorkQuery, WorkReadResult<byte[]>>
{
    public async Task<WorkReadResult<byte[]>> Handle(GetWorkQuery request, CancellationToken cancellationToken)
    {
        var read = await reader.OpenAsync(request.Work, cancellationToken, OfferWanted.SaleOrTip);
        if (read.Value is not { } work) return read.Outcome;
        var (game, edition) = (work.Game, work.Edition);
        var root = $"/api/works/{game.Access.Id}";
        var query = $"?releaseId={work.ReleaseId}" + (request.Work.Preview ? "&preview=true" : "");
        var page = JsonSerializer.SerializeToUtf8Bytes(new WorkView(game.Access.Id, game.Slug, game.Title,
            game.Description, game.Kind, game.Maker, game.Labels ?? [], game.Work!, game.Tags ?? [], game.Rating.Notes, work.ReleaseId, edition,
            edition.Images.Select(image => new WorkImageView(image.Id, image.AltText, image.Caption,
                $"{root}/images/{image.Id}/preview{query}", $"{root}/images/{image.Id}/{(work.PreviewOnly ? "preview" : "full")}{query}",
                image.MediaType, image.Animated)).ToArray(),
            edition.ClipAudioId is { } clip ? $"{root}/audio/{clip}{query}" : null,
            edition.AudioId is { } audio ? $"{root}/audio/{audio}{query}" : null,
            game.SupportUrl is { Length: > 0 } support ? support : null, TitleColor.Shown(game.Color),
            game.Kind == PublicationKinds.Image ? work.Files : null, game.Purchase, game.Tip, game.RemixCredit), JsonSerializerOptions.Web);
        var room = await meter.CountAsync(game.Access.WorkspaceId, work.DeliveryLimitMb, request.Work.Subject, page.Length, cancellationToken);
        return room == DownloadRoom.Counted ? new WorkReadResult<byte[]>(WorkReadOutcome.Ok, page) : room.Refusal();
    }
}

public sealed record WorkImage(MediaReadGrant Grant, string? DownloadName);

/// <summary>
/// <c>GET|HEAD /api/works/{gameId}/images/{mediaId}/{rendition}</c>: an image of the edition. Only a full image can be
/// downloaded, and only when the edition allows it. A paid set includes its first graphic. A HEAD (<see cref="Metered"/> false) counts nothing.
/// </summary>
public sealed record ReadWorkImageQuery(WorkRequest Work, Guid MediaId, string Rendition, bool Download, bool Metered)
    : IRequest<WorkReadResult<WorkImage>>;

public sealed class ReadWorkImageQueryHandler(WorkReader reader, IGameMediaRepository media, IDeliveryMeter meter)
    : IRequestHandler<ReadWorkImageQuery, WorkReadResult<WorkImage>>
{
    public async Task<WorkReadResult<WorkImage>> Handle(ReadWorkImageQuery request, CancellationToken cancellationToken)
    {
        if (!MediaRenditions.IsName(request.Rendition)) return WorkReadOutcome.NotFound;
        var read = await reader.OpenAsync(request.Work, cancellationToken);
        if (read.Value is not { } work) return read.Outcome;
        if (work.PreviewOnly && request.Rendition == "full" ||
            request.Download && (!work.Edition.AllowDownload || request.Rendition != "full") ||
            !work.Edition.Images.Any(image => image.Id == request.MediaId)) return WorkReadOutcome.NotFound;
        var image = await media.GetAsync(request.Work.GameId, request.MediaId, cancellationToken);
        if (image?.Status != GameMediaStatus.Ready ||
            image.Renditions.FirstOrDefault(r => r.Name == request.Rendition) is not { } file)
            return WorkReadOutcome.NotFound;
        if (request.Metered && await meter.CountAsync(work.Game.Access.WorkspaceId, work.DeliveryLimitMb,
            request.Work.Subject, file.Bytes, cancellationToken) is not DownloadRoom.Counted and var room) return room.Refusal();
        var vector = request.Rendition == "full" && image.SourceFormat.IsSvg();
        return new WorkReadResult<WorkImage>(WorkReadOutcome.Ok, new WorkImage(
            new MediaReadGrant(request.MediaId, file, Public: false, MaxAgeSeconds: 0, Svg: vector),
            request.Download ? $"{work.Game.Slug}-{request.MediaId:N}.{(vector ? "svg" : "webp")}" : null));
    }
}
