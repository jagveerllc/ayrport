using Ayrport.Application.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class FeaturedTitles(AyrportDbContext db) : IFeaturedTitles
{
    public Task<bool> HasAsync(Guid workId, CancellationToken ct = default) =>
        db.Works.AnyAsync(g => g.Id == workId && g.IsFeatured, ct);

    public Task SetAsync(Guid workId, bool featured, CancellationToken ct = default) =>
        db.Works.Where(g => g.Id == workId).ExecuteUpdateAsync(set => set.SetProperty(g => g.IsFeatured, featured), ct);
}
