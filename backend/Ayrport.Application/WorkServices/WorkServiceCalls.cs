using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Application.WorkServices;

/// <summary>What the format calls the reasons why a request wasn't done. With all but the last, nothing has changed.</summary>
public static class ServiceErrors
{
    public const string Unsupported = "unsupported";
    public const string Unavailable = "unavailable";
    public const string Invalid = "invalid";
    public const string NotFound = "not-found";
    public const string Conflict = "conflict";
    public const string TooLarge = "too-large";
    public const string Full = "full";
    public const string Busy = "busy";

    /// <summary>Nobody knows whether it was done.</summary>
    public const string Failed = "failed";
}

/// <summary>A request that wasn't done: one of <see cref="ServiceErrors"/>, and a sentence for its developer.</summary>
public sealed class WorkServiceException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;

    public int Status => Code switch
    {
        ServiceErrors.NotFound or ServiceErrors.Unavailable => 404,
        ServiceErrors.Conflict or ServiceErrors.Full => 409,
        ServiceErrors.TooLarge => 413,
        ServiceErrors.Busy => 429,
        ServiceErrors.Failed => 503,
        _ => 400
    };
}

/// <summary>Who a request is for: the title, the signed-in player, and whether they are its maker trying a version.</summary>
/// <param name="Test">Scores, achievements and rooms of tests are apart from the players'. Saves and settings are the same.</param>
public sealed record WorkServiceCaller(Guid WorkId, string Subject, bool Test)
{
    /// <summary>What the others in a room know this player by. It is another one in every title.</summary>
    public string PlayerId => WorkPlayerIds.For(WorkId, Subject);
}

/// <summary>The answer to a request: its result, which can be null, or why it wasn't done.</summary>
public sealed record WorkServiceAnswer(object? Result, WorkServiceException? Error = null);

/// <summary>The access check that every request begins with.</summary>
public interface IWorkServiceAccess
{
    /// <summary>The player may play (or test) the title now. Otherwise <see cref="ServiceErrors.Unavailable"/>, whatever the reason.</summary>
    Task RequireAsync(WorkServiceCaller caller, CancellationToken ct = default);
}

public sealed class WorkServiceAccess(WorkReadService access) : IWorkServiceAccess
{
    public async Task RequireAsync(WorkServiceCaller caller, CancellationToken ct = default)
    {
        bool open;
        try
        {
            open = (await access.ReadAsync(caller.WorkId, caller.Subject, caller.Test, ct)).Work is not null;
        }
        // Nobody could say whether they may, and nothing was done yet.
        catch (ProblemException) { open = false; }
        if (!open) throw new WorkServiceException(ServiceErrors.Unavailable, "This title isn't available now.");
    }
}

/// <summary>
/// <c>POST /api/works/{workId}/services</c>: one request of a running work, as <c>spec/messages.md</c> of the format has it, for a
/// signed-in player. Access comes first. Then <see cref="WorkServiceRequests"/> reads the request, whose handler has its rules.
/// </summary>
/// <param name="ReleaseId">
/// The version that runs, which has the boards and achievements: one that people get, or got when they started. Null for the active one.
/// </param>
public sealed record CallWorkServiceCommand(string Subject, Guid WorkId, Guid? ReleaseId, bool Test, string? Service,
    JsonElement With) : IRequest<WorkServiceAnswer>
{
    /// <summary>After this the work hears that nobody knows, and can ask again.</summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(10);
}

public sealed class CallWorkServiceCommandHandler(IWorkServiceAccess access, IStudioWorkStore works, IWorkReleaseStore releases,
    ISender sender, TimeProvider clock) : IRequestHandler<CallWorkServiceCommand, WorkServiceAnswer>
{
    public async Task<WorkServiceAnswer> Handle(CallWorkServiceCommand request, CancellationToken cancellationToken)
    {
        var caller = new WorkServiceCaller(request.WorkId, request.Subject, request.Test);
        using var limit = new CancellationTokenSource(CallWorkServiceCommand.TimeLimit, clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            await access.RequireAsync(caller, either.Token);
            var release = request.ReleaseId ?? (request.Test ? null
                : (await works.FindAsync(request.WorkId, edit: false, either.Token))?.ActiveReleaseId);
            if (release is not { } id || await releases.FindReleaseAsync(request.WorkId, id, validatedOnly: true, edit: false,
                    either.Token) is not { Contents: { } contents } version || !request.Test && !version.WasLive)
                throw new WorkServiceException(ServiceErrors.Unavailable, "This version isn't there any more. Open the title again.");
            return new(await sender.Send(WorkServiceRequests.Read(caller, contents, request.Service, request.With), either.Token));
        }
        catch (WorkServiceException error)
        {
            return new(null, error);
        }
        catch (Exception) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return new(null, new WorkServiceException(ServiceErrors.Failed, "It took too long, and may still have been done. Try again."));
        }
    }
}

/// <summary>A live socket ticket: one room of one title, for one player, until it is redeemed or expires.</summary>
public sealed record SocketTicket(string Hash, Guid WorkId, Guid RoomId, string Subject, bool Test, DateTimeOffset CheckedAt);

public interface ISocketTicketStore
{
    /// <summary>The ticket with this hash for the room, unexpired at <paramref name="now"/>.</summary>
    Task<SocketTicket?> FindAsync(string hash, Guid workId, Guid roomId, DateTimeOffset now,
        CancellationToken ct = default);

    /// <summary>Deletes the unexpired ticket; true only for the one request that did.</summary>
    Task<bool> RedeemAsync(string hash, DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>
/// The first step of a room socket's handshake: the live ticket the socket's first message names, for this title and
/// room. Null when there is none (expired, used, or another room's). The endpoint then counts the handshake against
/// the ticket's player before <see cref="OpenRoomSocketCommand"/> spends it.
/// </summary>
public sealed record FindSocketTicketQuery(string Token, Guid WorkId, Guid RoomId) : IRequest<SocketTicket?>;

public sealed class FindSocketTicketQueryHandler(ISocketTicketStore tickets, TimeProvider clock)
    : IRequestHandler<FindSocketTicketQuery, SocketTicket?>
{
    public Task<SocketTicket?> Handle(FindSocketTicketQuery request, CancellationToken cancellationToken) =>
        tickets.FindAsync(SecretTokens.Hash(request.Token), request.WorkId, request.RoomId, clock.GetUtcNow(),
            cancellationToken);
}

/// <summary>
/// Spends the ticket (single use, still unexpired as of when it was found) and checks that its player may still play
/// the title and is present in the room. False ends the handshake.
/// </summary>
public sealed record OpenRoomSocketCommand(SocketTicket Ticket) : IRequest<bool>;

public sealed class OpenRoomSocketCommandHandler(ISocketTicketStore tickets, IWorkServiceAccess access,
    IWorkRoomStore rooms, TimeProvider clock) : IRequestHandler<OpenRoomSocketCommand, bool>
{
    public async Task<bool> Handle(OpenRoomSocketCommand request, CancellationToken cancellationToken)
    {
        var ticket = request.Ticket;
        return await tickets.RedeemAsync(ticket.Hash, ticket.CheckedAt, cancellationToken) &&
            await WorkRoomMembership.IsMemberAsync(access, rooms, clock,
                new WorkServiceCaller(ticket.WorkId, ticket.Subject, ticket.Test), ticket.RoomId,
                cancellationToken);
    }
}
