using Ayrport.Application.WorkServices;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Room socket tickets (<see cref="ISocketTicketStore"/>).</summary>
public sealed class SocketTicketStore(AyrportDbContext db) : ISocketTicketStore
{
    public async Task<SocketTicket?> FindAsync(string hash, Guid workId, Guid roomId, DateTimeOffset now,
        CancellationToken ct = default)
    {
        var ticket = await db.WorkSocketTickets.AsNoTracking().SingleOrDefaultAsync(x => x.Hash == hash &&
            x.WorkId == workId && x.RoomId == roomId && x.ExpiresAt > now, ct);
        return ticket is null ? null : new SocketTicket(ticket.Hash, ticket.WorkId, ticket.RoomId, ticket.Subject,
            ticket.Preview, now);
    }

    public async Task<bool> RedeemAsync(string hash, DateTimeOffset now, CancellationToken ct = default) =>
        await db.WorkSocketTickets.Where(x => x.Hash == hash && x.ExpiresAt > now).ExecuteDeleteAsync(ct) == 1;
}
