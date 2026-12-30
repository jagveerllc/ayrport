namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Credentials used for automation cannot transfer a community copy. Apply before paging and
/// projecting any private metadata or edition text. Quotas still count every title in the workspace.
/// </summary>
public sealed class TitleReader(Func<bool> isAgent)
{
    public IQueryable<GameRecord> Titles(AyrportDbContext db) => isAgent()
        ? db.Games.Where(g => !db.RemixCopies.Any(c => c.GameId == g.Id))
        : db.Games;
}
