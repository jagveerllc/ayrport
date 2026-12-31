using System.Text.Json;
using Ayrport.Application.WorkServices;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Players;

/// <summary>One of the person's slots, with the title of its work.</summary>
public sealed record MySaveView(Guid WorkId, string WorkTitle, string? Language, string Slot, long Revision, DateTimeOffset UpdatedAt);

/// <summary>One saved slot in an export, with its work's title so a file explains itself.</summary>
public sealed record SaveExportItem(Guid WorkId, string WorkTitle, string Slot, long Revision,
    DateTimeOffset UpdatedAt, string DataJson);

public sealed record SavedDataView(JsonElement Data, long Revision, DateTimeOffset UpdatedAt);

/// <summary>
/// A player's own saves, across works. Nothing here asks whether the work can still be played: saves belong to the
/// player, so they stay readable, exportable and deletable after a work is unpublished, hidden, retired or its
/// publisher loses publishing.
/// </summary>
public interface IPlayerSaveStore
{
    /// <summary>The player's most recently updated slots across titles, at most <paramref name="take"/>.</summary>
    Task<IReadOnlyList<MySaveView>> ListAsync(string subject, int take, CancellationToken ct = default);

    /// <summary>
    /// The player's saves, all of them or one work's, ordered by work and slot. Each is read on its own when the
    /// caller asks for it, so a long export holds neither every save nor a database connection.
    /// </summary>
    IAsyncEnumerable<SaveExportItem> ExportAsync(string subject, Guid? workId, CancellationToken ct = default);

    /// <summary>
    /// Deletes the player's saves, all of them or one work's. Returns how many slots were deleted.
    /// </summary>
    Task<int> DeleteAsync(string subject, Guid? workId, CancellationToken ct = default);
}

/// <summary><c>GET /api/me/saves</c>: the person's 500 most recently updated slots, whatever happened to their titles.</summary>
public sealed record ListMySavesQuery(string Subject) : IRequest<IReadOnlyList<MySaveView>>;

/// <summary><c>GET /api/me/saves/{workId}/{slot}</c>: null for an empty slot.</summary>
public sealed record GetMySaveQuery(string Subject, Guid WorkId, string Slot) : IRequest<SavedDataView?>;

/// <summary><c>DELETE /api/me/saves/{workId}/{slot}?revision=</c>: only the save that the person saw.</summary>
public sealed record DeleteMySaveCommand(string Subject, Guid WorkId, string Slot, long Revision) : IRequest<MySaveDeletion>;

public enum MySaveDeletion { Deleted, Gone, Changed }

public sealed class MySavesHandler(IPlayerSaveStore mine, IWorkSaveStore saves) : IRequestHandler<ListMySavesQuery, IReadOnlyList<MySaveView>>,
    IRequestHandler<GetMySaveQuery, SavedDataView?>, IRequestHandler<DeleteMySaveCommand, MySaveDeletion>
{
    public Task<IReadOnlyList<MySaveView>> Handle(ListMySavesQuery request, CancellationToken cancellationToken) =>
        mine.ListAsync(request.Subject, 500, cancellationToken);

    public async Task<SavedDataView?> Handle(GetMySaveQuery request, CancellationToken cancellationToken) =>
        await saves.FindAsync(request.WorkId, request.Subject, request.Slot, cancellationToken) is { } save
            ? new(JsonElement.Parse(save.DataJson), save.Slot.Revision, save.Slot.SavedAt) : null;

    public async Task<MySaveDeletion> Handle(DeleteMySaveCommand request, CancellationToken cancellationToken) =>
        await saves.FindAsync(request.WorkId, request.Subject, request.Slot, cancellationToken) is null ? MySaveDeletion.Gone
            : await saves.DeleteAsync(request.WorkId, request.Subject, request.Slot, request.Revision, cancellationToken)
                ? MySaveDeletion.Deleted : MySaveDeletion.Changed;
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
