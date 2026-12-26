using Ayrport.Application.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class FeaturedTitles(AyrportDbContext db) : IFeaturedTitles
{
    public Task<bool> HasAsync(Guid gameId, CancellationToken ct = default) =>
        db.Games.AnyAsync(g => g.Id == gameId && g.IsFeatured, ct);

    public Task SetAsync(Guid gameId, bool featured, CancellationToken ct = default) =>
        db.Games.Where(g => g.Id == gameId).ExecuteUpdateAsync(set => set.SetProperty(g => g.IsFeatured, featured), ct);
}
