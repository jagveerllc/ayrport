using Ayrport.Application.GameServices;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Room socket tickets (<see cref="ISocketTicketStore"/>).</summary>
public sealed class SocketTicketStore(AyrportDbContext db) : ISocketTicketStore
{
    public async Task<SocketTicket?> FindAsync(string hash, Guid gameId, Guid roomId, DateTimeOffset now,
        CancellationToken ct = default)
    {
        var ticket = await db.GameSocketTickets.AsNoTracking().SingleOrDefaultAsync(x => x.Hash == hash &&
            x.GameId == gameId && x.RoomId == roomId && x.ExpiresAt > now, ct);
        return ticket is null ? null : new SocketTicket(ticket.Hash, ticket.GameId, ticket.RoomId, ticket.Subject,
            ticket.Preview, now);
    }

    public async Task<bool> RedeemAsync(string hash, DateTimeOffset now, CancellationToken ct = default) =>
        await db.GameSocketTickets.Where(x => x.Hash == hash && x.ExpiresAt > now).ExecuteDeleteAsync(ct) == 1;
}
