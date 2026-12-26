using Ayrport.Application.Media;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.Access;

public sealed record StoryFilter(string? Language = null, int? MinMinutes = null, int? MaxMinutes = null,
    bool? Narrated = null)
{
    public bool IsValid() => (Language is null || StoryMetadata.KnownLanguage(Language)) &&
        MinMinutes is null or >= 1 and <= 1440 && MaxMinutes is null or >= 1 and <= 1440 &&
        !(MaxMinutes < MinMinutes);
}

public sealed record ContinueReadingQuery(string? Subject) : IRequest<IReadOnlyList<GameCardView>?>;

/// <summary>
/// Only persisted checkpoints may nominate a title. Limit the checks, refresh eligibility on every
/// request, and never send save values, path choices or mature titles to the Home page.
/// </summary>
public sealed class ContinueReadingQueryHandler(IGameSaveStore saves, GameReadService access,
    IGameMediaRepository media, IGameLikes likes, StoryOptions stories)
    : IRequestHandler<ContinueReadingQuery, IReadOnlyList<GameCardView>?>
{
    private const int Wanted = 8;

    public async Task<IReadOnlyList<GameCardView>?> Handle(ContinueReadingQuery request, CancellationToken ct)
    {
        if (request.Subject is not { } subject) return null;
        var rows = await saves.ListMineAsync(subject, GameCatalogService.PageSize * SaveSlots.MaxSlots, ct);
        var saved = rows.Where(row => row.Slot == "autosave").Take(GameCatalogService.PageSize)
            .Select(row => row.GameId).ToList();
        var titles = await access.ReadPlayableAsync(saved, subject, Wanted, ListCatalogQuery.Budget,
            game => game.Story is null || stories.Discovery && !game.Rating.IsMature, ct);
        return await GameCards.CatalogAsync(titles.Select(title => title.Game!).ToList(), media, likes, ct);
    }
}
