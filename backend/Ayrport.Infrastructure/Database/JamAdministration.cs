using System.Security.Cryptography;
using System.Text;
using Ayrport.Application.Jams;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Keyset pages of current jams and entries. PostgreSQL's row token changes even for a revert.</summary>
public sealed class JamAdministration(AyrportDbContext db) : IJamAdministration
{
    private sealed record JamRow(Guid Id, string Title, string Theme, string Description, DateTimeOffset StartsAt,
        DateTimeOffset EndsAt, DateTimeOffset VotingEndsAt, string Version)
    {
        public ManagedJam Item() => new(new(Id, Title, Theme, Description, StartsAt, EndsAt, VotingEndsAt),
            Digest($"{Id:N}:{Version}"));
    }

    private sealed record EntryRow(Guid JamId, Guid GameId, string Title, DateTimeOffset EnteredAt, string Version)
    {
        public ManagedEntry Item() => new(JamId, GameId, Title, EnteredAt, Digest($"{JamId:N}:{GameId:N}:{Version}"));
    }

    private static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public async Task<IReadOnlyList<ManagedJam>> ListAsync(Guid? after, string query, int take, CancellationToken ct)
    {
        var rows = db.Database.SqlQuery<JamRow>($"""
            SELECT j.*, j.xmin::text AS "Version" FROM "Jams" j
            """);
        if (after is { } id) rows = rows.Where(j => j.Id.CompareTo(id) > 0);
        if (query.Length > 0) rows = rows.Where(j => j.Title.ToLower().Contains(query.ToLower()));
        return (await rows.OrderBy(j => j.Id).Take(take).ToListAsync(ct)).Select(j => j.Item()).ToArray();
    }

    public async Task<IReadOnlyList<ManagedEntry>> EntriesAsync(string? after, string query, int take, CancellationToken ct)
    {
        var rows = db.Database.SqlQuery<EntryRow>($"""
            SELECT e."JamId", e."GameId", j."Title", e."EnteredAt", e.xmin::text AS "Version"
            FROM "JamEntries" e JOIN "Jams" j ON j."Id" = e."JamId"
            """);
        if (ManagedEntry.Parse(after, out var jam, out var game))
            rows = rows.Where(e => e.JamId.CompareTo(jam) > 0 || e.JamId == jam && e.GameId.CompareTo(game) > 0);
        if (query.Length > 0) rows = rows.Where(e => e.Title.ToLower().Contains(query.ToLower()));
        return (await rows.OrderBy(e => e.JamId).ThenBy(e => e.GameId).Take(take).ToListAsync(ct))
            .Select(e => e.Item()).ToArray();
    }

    public async Task<ManagedJam?> LockAsync(Guid id, CancellationToken ct)
    {
        await LockJamAsync(id, ct);
        return (await db.Database.SqlQuery<JamRow>($"""
            SELECT j.*, j.xmin::text AS "Version" FROM "Jams" j WHERE j."Id" = {id} FOR UPDATE
            """).SingleOrDefaultAsync(ct))?.Item();
    }

    public async Task<ManagedEntry?> LockEntryAsync(Guid id, Guid game, CancellationToken ct)
    {
        await LockJamAsync(id, ct);
        return (await db.Database.SqlQuery<EntryRow>($"""
            SELECT e."JamId", e."GameId", j."Title", e."EnteredAt", e.xmin::text AS "Version"
            FROM "JamEntries" e JOIN "Jams" j ON j."Id" = e."JamId"
            WHERE e."JamId" = {id} AND e."GameId" = {game} FOR UPDATE OF e
            """).SingleOrDefaultAsync(ct))?.Item();
    }

    private Task LockJamAsync(Guid id, CancellationToken ct)
    {
        var key = $"jam:{id}";
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }
}
