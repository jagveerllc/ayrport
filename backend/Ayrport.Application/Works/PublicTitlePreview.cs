using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.Works;

/// <summary>The part of a listed title that search engines and visitors without scripts can read.</summary>
public sealed record PublicTitlePreview(WorkCard Title, string? Controls, IReadOnlyList<PreviewImage> Pictures,
    IReadOnlyList<WorkCard> Related);

public sealed record PreviewImage(string Url, string Alt);

public sealed record GetTitlePreviewQuery(Guid Id) : IRequest<PublicTitlePreview?>;

public sealed class GetTitlePreviewQueryHandler(IWorkCatalog works, ISender sender, TimeProvider clock)
    : IRequestHandler<GetTitlePreviewQuery, PublicTitlePreview?>
{
    public async Task<PublicTitlePreview?> Handle(GetTitlePreviewQuery request, CancellationToken cancellationToken)
    {
        // Never inherit the caller's access. A share link may get a head, but only listed
        // work gets a body, structured data and links from other public pages.
        if (await works.FindOpenAsync(request.Id, cancellationToken) is not { Listed: true } open) return null;
        var work = open.Card;
        string? controls = null;
        var pictures = new List<PreviewImage>();
        if (work.Kind == PublicationKinds.Game && work.Purchase is null)
        {
            var details = await sender.Send(new GetGameDetailsQuery(null, work.Id, false), cancellationToken);
            if (details.Game is { RequiresAcknowledgement: false, Purchase: null } game)
            {
                controls = game.Controls;
                foreach (var image in game.Media.Gallery.Where(i => i.Public))
                {
                    var src = image.Renditions.Values.Where(r => r.MediaType == "image/webp")
                        .MinBy(r => Math.Abs(r.Width - 600))?.Url;
                    if (src is null || src == work.CoverUrl) continue;
                    pictures.Add(new(src, image.AltText));
                    if (pictures.Count == 2) break;
                }
            }
        }

        // Query the public catalog, with the same audience, entitlement and moderation
        // checks as browsing anonymously. Prefer the same genre within each medium.
        var genre = work.Labels.FirstOrDefault(l => l.StartsWith("genre:", StringComparison.Ordinal));
        var page = await works.PageAsync(new WorkSearch(work.Kind, [], null, WorkSorts.New, new(0, clock.GetUtcNow()),
            Labels: genre is null ? null : [new LabelFilter([genre])],
            Category: work.Artifact?.Categories.FirstOrDefault()), viewer: null, cancellationToken);
        return new(work, controls, pictures, page.Items.Where(item => item.Id != work.Id).Take(3).ToArray());
    }
}
