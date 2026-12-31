using MediatR;

namespace Ayrport.Application.Access;

/// <summary>
/// What someone agreed to see in this browser: a title's content notes as they read them. Only the app's own origin asks.
/// A launch carries the notice it was made for.
/// </summary>
public interface INoticeConfirmations
{
    bool Confirmed(Guid workId, string notice, string? subject);
    void Confirm(Guid workId, string notice, string? subject);
}

/// <summary><c>POST /api/works/{workId}/acknowledge</c>: false unless these are the title's content notes now.</summary>
public sealed record ConfirmNoticeCommand(Guid Id, string? Subject, IReadOnlyList<string>? Notes) : IRequest<bool>;

public sealed class ConfirmNoticeCommandHandler(WorkReadService access, INoticeConfirmations confirmations)
    : IRequestHandler<ConfirmNoticeCommand, bool>
{
    public async Task<bool> Handle(ConfirmNoticeCommand command, CancellationToken ct)
    {
        var read = await access.ReadNoticeAsync(command.Id, command.Subject, ct);
        if (read.Work?.Content is not { } content || command.Notes is null || !content.Notes.SequenceEqual(command.Notes) ||
            content.NoticeVersion() is not { } notice)
            return false;
        confirmations.Confirm(command.Id, notice, command.Subject);
        return true;
    }
}
