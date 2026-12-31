using Ayrport.Application.Works;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Asks;

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/works/{workId}/draft/asks/{askId}/outcome</c>: whether the change is in the draft now. The page has
/// saved the draft before it says so.
/// </summary>
public sealed record DecideAskCommand(string? Subject, string WorkspaceId, Guid WorkId, Guid AskId, AskOutcome Outcome) : IRequest<bool>;

public sealed class DecideAskCommandValidator : AbstractValidator<DecideAskCommand>
{
    public DecideAskCommandValidator() => RuleFor(x => x.Outcome).IsInEnum();
}

public sealed class DecideAskCommandHandler(DraftAccess access, IAskStore asks) : IRequestHandler<DecideAskCommand, bool>
{
    public async Task<bool> Handle(DecideAskCommand request, CancellationToken cancellationToken) =>
        await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken) is not null &&
        await asks.DecideAsync(request.WorkId, request.AskId, request.Outcome, cancellationToken);
}

/// <summary>
/// <c>DELETE /api/workspaces/{workspaceId}/works/{workId}/draft/asks/{askId}</c>: stops an ask. What the model has already written is charged,
/// and nothing is changed.
/// </summary>
public sealed record StopAskCommand(string? Subject, string WorkspaceId, Guid WorkId, Guid AskId) : IRequest<bool>;

public sealed class StopAskCommandHandler(DraftAccess access, IAskStore asks) : IRequestHandler<StopAskCommand, bool>
{
    public async Task<bool> Handle(StopAskCommand request, CancellationToken cancellationToken)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken) is null ||
            await asks.FindAsync(request.WorkId, request.AskId, cancellationToken) is null) return false;
        await asks.FailAsync(request.AskId, IAskStore.Stopped, "Stopped. Nothing was changed.", cancellationToken);
        return true;
    }
}
