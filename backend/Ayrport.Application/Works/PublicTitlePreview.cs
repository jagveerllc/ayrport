using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.Works;

/// <summary>The part of a listed title that search engines and visitors without scripts can read.</summary>
/// <param name="HowTo">How to play it, as its file says.</param>
public sealed record PublicTitlePreview(WorkCard Title, string? HowTo, IReadOnlyList<PreviewImage> Pictures,
    IReadOnlyList<WorkCard> Related);

public sealed record PreviewImage(string Url, string Alt);

public sealed record GetTitlePreviewQuery(Guid Id) : IRequest<PublicTitlePreview?>;

public sealed class GetTitlePreviewQueryHandler(IWorkCatalog works, IWorkRepository versions, ISender sender, TimeProvider clock)
    : IRequestHandler<GetTitlePreviewQuery, PublicTitlePreview?>
{
    public async Task<PublicTitlePreview?> Handle(GetTitlePreviewQuery request, CancellationToken cancellationToken)
    {
        // Never inherit the caller's access. A share link may get a head, but only listed
        // work gets a body, structured data and links from other public pages.
        if (await works.FindOpenAsync(request.Id, cancellationToken) is not { Listed: true } open) return null;
        var card = open.Card;
        string? howTo = null;
        var pictures = new List<PreviewImage>();
        if (card.Purchase is null)
        {
            var details = await sender.Send(new GetWorkDetailsQuery(null, card.Id, false), cancellationToken);
            if (details.Work is { RequiresAcknowledgement: false, Purchase: null } work)
            {
                howTo = (await versions.GetActiveAsync(card.Id, cancellationToken))?.Contents.Display?.HowTo;
                foreach (var image in work.Media.Gallery.Where(i => i.Public))
                {
                    var src = image.Renditions.Values.Where(r => r.MediaType == "image/webp")
                        .MinBy(r => Math.Abs(r.Width - 600))?.Url;
                    if (src is null || src == card.CoverUrl) continue;
                    pictures.Add(new(src, image.AltText));
                    if (pictures.Count == 2) break;
                }
            }
        }

        // Query the public catalog, with the same audience, entitlement and moderation
        // checks as browsing anonymously. Prefer the same genre within each medium.
        var genre = card.Labels.FirstOrDefault(l => l.StartsWith("genre:", StringComparison.Ordinal));
        var page = await works.PageAsync(new WorkSearch([], new(0, clock.GetUtcNow()),
            Labels: genre is null ? null : [new LabelFilter([genre])],
            Category: card.Categories.FirstOrDefault()), viewer: null, cancellationToken);
        return new(card, howTo, pictures, page.Items.Where(item => item.Id != card.Id).Take(3).ToArray());
    }
}
