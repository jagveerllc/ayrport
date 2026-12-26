using Ayrport.Application.Jams;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class JamRecord
{
    public Guid Id { get; set; }
    public required string Title { get; set; }
    public required string Theme { get; set; }
    public required string Description { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public DateTimeOffset VotingEndsAt { get; set; }
}

/// <summary>A game in a jam: one for each workspace. It goes when the game is deleted.</summary>
public sealed class JamEntryRecord
{
    public Guid JamId { get; set; }
    public Guid GameId { get; set; }
    public required string WorkspaceId { get; set; }
    public DateTimeOffset EnteredAt { get; set; }
}

/// <summary>A person's vote for an entry. Erased with their data.</summary>
public sealed class JamVoteRecord
{
    public Guid JamId { get; set; }
    public Guid GameId { get; set; }
    public required string Subject { get; set; }
    public DateTimeOffset VotedAt { get; set; }
}

public sealed class JamStore(AyrportDbContext db, ProfileDirectory people) : IJamStore
{
    public async Task<IReadOnlyList<(Jam Jam, int Entries)>> ListAsync(int take, CancellationToken ct = default) =>
        [.. (await db.Jams.AsNoTracking().OrderByDescending(j => j.StartsAt).ThenBy(j => j.Id).Take(take)
            .Select(j => new { Row = j, Entries = db.JamEntries.Count(e => e.JamId == j.Id && Public.Any(g => g.Id == e.GameId)) })
            .ToListAsync(ct)).Select(found => (Of(found.Row), found.Entries))];

    public async Task<Jam?> FindAsync(Guid id, CancellationToken ct = default) =>
        await db.Jams.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, ct) is { } row ? Of(row) : null;

    public async Task SaveAsync(Jam jam, CancellationToken ct = default)
    {
        var row = await db.Jams.SingleOrDefaultAsync(j => j.Id == jam.Id, ct);
        if (row is null) db.Jams.Add(row = new JamRecord { Id = jam.Id, Title = "", Theme = "", Description = "" });
        (row.Title, row.Theme, row.Description) = (jam.Title, jam.Theme, jam.Description);
        (row.StartsAt, row.EndsAt, row.VotingEndsAt) = (jam.StartsAt, jam.EndsAt, jam.VotingEndsAt);
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) =>
        await db.Jams.Where(j => j.Id == id).ExecuteDeleteAsync(ct) > 0;

    public async Task<IReadOnlyList<StoredEntry>> EntriesAsync(Guid id, CancellationToken ct = default) =>
        await db.JamEntries.AsNoTracking().Where(e => e.JamId == id).Select(e => new StoredEntry(e.GameId, e.WorkspaceId,
            db.JamVotes.Count(v => v.JamId == id && v.GameId == e.GameId))).ToListAsync(ct);

    public async Task<EntryChange> EnterAsync(Guid id, Guid gameId, string workspaceId, DateTimeOffset at,
        CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync($"jam:{id}", ct);
        if (await db.JamEntries.AnyAsync(e => e.JamId == id && e.GameId == gameId, ct)) return EntryChange.Done;
        var others = db.JamEntries.Where(e => e.JamId == id && e.WorkspaceId != workspaceId);
        if (await others.CountAsync(ct) >= Jam.MaxEntries) return EntryChange.Full;
        await db.JamEntries.Where(e => e.JamId == id && e.WorkspaceId == workspaceId).ExecuteDeleteAsync(ct);
        db.JamEntries.Add(new JamEntryRecord { JamId = id, GameId = gameId, WorkspaceId = workspaceId, EnteredAt = at });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return EntryChange.Done;
    }

    public Task LeaveAsync(Guid id, Guid gameId, CancellationToken ct = default) =>
        db.JamEntries.Where(e => e.JamId == id && e.GameId == gameId).ExecuteDeleteAsync(ct);

    public async Task<IReadOnlyList<Guid>> VotesAsync(Guid id, string subject, CancellationToken ct = default) =>
        await db.JamVotes.Where(v => v.JamId == id && v.Subject == subject).Select(v => v.GameId).ToListAsync(ct);

    public async Task<bool> VoteAsync(Guid id, Guid gameId, string subject, bool vote, DateTimeOffset at,
        CancellationToken ct = default)
    {
        var votes = db.JamVotes.Where(v => v.JamId == id && v.Subject == subject);
        if (!vote)
        {
            await votes.Where(v => v.GameId == gameId).ExecuteDeleteAsync(ct);
            return true;
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync($"jam-votes:{id}:{subject}", ct);
        if (await votes.AnyAsync(v => v.GameId == gameId, ct)) return true;
        if (await votes.CountAsync(ct) >= Jam.MaxVotes) return false;
        db.JamVotes.Add(new JamVoteRecord { JamId = id, GameId = gameId, Subject = subject, VotedAt = at });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<EnterableGame>> EnterableAsync(IReadOnlyCollection<string> workspaces,
        DateTimeOffset since, CancellationToken ct = default)
    {
        var ids = workspaces.ToArray();
        return await Public.Where(g => ids.Contains(g.WorkspaceId) && g.CreatedAt >= since)
            .OrderByDescending(g => g.CreatedAt).Take(100)
            .Select(g => new EnterableGame(g.Id, g.LiveTitle, g.WorkspaceId)).ToListAsync(ct);
    }

    private IQueryable<GameRecord> Public
    {
        get
        {
            var makers = people.VisibleTo(null);
            return db.Games.AsNoTracking().Where(g => g.Kind == PublicationKinds.Game && g.IsPublished &&
                g.Audience == GameAudience.Public && g.HiddenAt == null && g.RetiredAt == null &&
                makers.Any(p => p.Id == g.WorkspaceId));
        }
    }

    private Task LockAsync(string key, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);

    private static Jam Of(JamRecord row) =>
        new(row.Id, row.Title, row.Theme, row.Description, row.StartsAt, row.EndsAt, row.VotingEndsAt);
}
