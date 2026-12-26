using Ayrport.Application.Players;
using Ayrport.Infrastructure.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>A player who shows their name next to their scores.</summary>
public sealed class NamedPlayerRecord
{
    public required string Subject { get; init; }
}

public sealed class PlayerNameStore(AyrportDbContext db, ProfileDirectory people) : IPlayerNameStore
{
    public Task<bool> IsShownAsync(string subject, CancellationToken ct = default) =>
        db.NamedPlayers.AnyAsync(n => n.Subject == subject, ct);

    public Task SetAsync(string subject, bool shown, CancellationToken ct = default) => shown
        ? db.Database.ExecuteSqlInterpolatedAsync(
            $"""INSERT INTO "NamedPlayers" ("Subject") VALUES ({subject}) ON CONFLICT DO NOTHING""", ct)
        : db.NamedPlayers.Where(n => n.Subject == subject).ExecuteDeleteAsync(ct);

    public async Task<IReadOnlyDictionary<string, ProfileSummary>> FindAsync(IReadOnlyCollection<string> subjects,
        string? viewer, CancellationToken ct = default)
    {
        var ids = subjects.Distinct(StringComparer.Ordinal).ToArray();
        var seen = await people.SeenByAsync(viewer, ct);
        return (await seen.AsNoTracking().Where(p => p.Handle != null && ids.Contains(p.Sub) &&
                db.NamedPlayers.Any(n => n.Subject == p.Sub)).ToListAsync(ct))
            .DistinctBy(p => p.Sub).ToDictionary(p => p.Sub!, p => p.Summary(), StringComparer.Ordinal);
    }
}
