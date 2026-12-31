using FluentValidation;
using MediatR;

namespace Ayrport.Application.Players;

/// <summary>One saved slot in an export, with its work's title so a file explains itself.</summary>
public sealed record SaveExportItem(Guid WorkId, string WorkTitle, string Slot, Guid Revision,
    DateTimeOffset UpdatedAt, string DataJson);

/// <summary>
/// A player's own saves, across works. Nothing here asks whether the work can still be played: saves belong to the
/// player, so they stay readable, exportable and deletable after a work is unpublished, hidden, retired or its
/// publisher loses publishing.
/// </summary>
public interface IPlayerSaveStore
{
    /// <summary>
    /// The player's saves, all of them or one work's, ordered by work and slot. Each is read on its own when the
    /// caller asks for it, so a long export holds neither every save nor a database connection.
    /// </summary>
    IAsyncEnumerable<SaveExportItem> ExportAsync(string subject, Guid? workId, CancellationToken ct = default);

    /// <summary>
    /// Deletes the player's saves, all of them or one work's, with their recorded save requests (so a retried write
    /// can't replay a result for a save that is gone). Returns how many slots were deleted.
    /// </summary>
    Task<int> DeleteAsync(string subject, Guid? workId, CancellationToken ct = default);
}

/// <summary><c>GET /api/me/saves/export[?workId=]</c>: the player's saves as one JSON document.</summary>
public sealed record ExportMySavesQuery(string Subject, Guid? WorkId) : IRequest<IAsyncEnumerable<SaveExportItem>>;

public sealed class ExportMySavesQueryValidator : AbstractValidator<ExportMySavesQuery>
{
    public ExportMySavesQueryValidator()
    {
        RuleFor(x => x.Subject).NotEmpty();
        RuleFor(x => x.WorkId).NotEqual(Guid.Empty).WithMessage("Name a game, or leave it out for every save.");
    }
}

public sealed class ExportMySavesQueryHandler(IPlayerSaveStore saves)
    : IRequestHandler<ExportMySavesQuery, IAsyncEnumerable<SaveExportItem>>
{
    public Task<IAsyncEnumerable<SaveExportItem>> Handle(ExportMySavesQuery request,
        CancellationToken cancellationToken) =>
        Task.FromResult(saves.ExportAsync(request.Subject, request.WorkId, cancellationToken));
}

/// <summary>
/// <c>DELETE /api/me/saves/{workId}</c> and <c>DELETE /api/me/saves</c>: deletes every slot the player saved for
/// one work, or for every work. Idempotent: deleting what is already gone succeeds. Returns the number of slots.
/// </summary>
public sealed record DeleteMySavesCommand(string Subject, Guid? WorkId) : IRequest<int>;

public sealed class DeleteMySavesCommandValidator : AbstractValidator<DeleteMySavesCommand>
{
    public DeleteMySavesCommandValidator()
    {
        RuleFor(x => x.Subject).NotEmpty();
        RuleFor(x => x.WorkId).NotEqual(Guid.Empty);
    }
}

public sealed class DeleteMySavesCommandHandler(IPlayerSaveStore saves) : IRequestHandler<DeleteMySavesCommand, int>
{
    public Task<int> Handle(DeleteMySavesCommand request, CancellationToken cancellationToken) =>
        saves.DeleteAsync(request.Subject, request.WorkId, cancellationToken);
}
