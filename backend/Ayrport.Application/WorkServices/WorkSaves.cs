using System.Text.Json;
using Ayrport.Application.Players;
using MediatR;

namespace Ayrport.Application.WorkServices;

public static class WorkSaves
{
    /// <summary>The slots of one player in one title. The format wants at least as many.</summary>
    public const int MaxSlots = 10;

    public const int MaxBytes = 1024 * 1024;

    /// <summary>
    /// What one player's saves of all titles take up in the database. Without it one account could fill ten slots of every title
    /// there is, and with a few more the disk that everything else needs.
    /// </summary>
    public const int MaxPlayerBytes = 100 * 1024 * 1024;
}

/// <summary>A save without its data.</summary>
/// <param name="Revision">Goes up with every save of the slot, and never begins again.</param>
/// <param name="SavedBy">The version of the work that wrote it.</param>
public sealed record SavedSlot(string Slot, long Revision, DateTimeOffset SavedAt, string SavedBy);

/// <summary>A save as its work gets it back.</summary>
public sealed record LoadedSave(string Slot, JsonElement Data, long Revision, DateTimeOffset SavedAt, string SavedBy);

public sealed record SavedSlots(IReadOnlyList<SavedSlot> Saves);

/// <summary>A save as it is stored.</summary>
/// <param name="Before">The revision that was sent when it was made. Null for the first one in its slot.</param>
public sealed record StoredSave(SavedSlot Slot, string DataJson, long? Before);

/// <param name="Before">The revision that it replaces. Null for an empty slot.</param>
public sealed record SaveWrite(Guid WorkId, string Subject, string Slot, JsonElement Data, long? Before, string SavedBy,
    DateTimeOffset Now);

public enum SaveOutcome { Saved, Changed, SlotsFull, PlayerFull }

public interface IWorkSaveStore
{
    /// <summary>The player's slots in the title, ordered by name.</summary>
    Task<IReadOnlyList<SavedSlot>> ListAsync(Guid workId, string subject, CancellationToken ct = default);

    Task<StoredSave?> FindAsync(Guid workId, string subject, string slot, CancellationToken ct = default);

    /// <summary>
    /// Stores the data when the slot is still at the revision that it replaces, within <see cref="WorkSaves.MaxSlots"/> and
    /// <see cref="WorkSaves.MaxPlayerBytes"/>. The same write again gets the answer of the first one: a work that didn't hear
    /// it can ask again (MSG-15). The writes of one player in one title come one after the other.
    /// </summary>
    Task<(SaveOutcome Outcome, SavedSlot? Saved)> SaveAsync(SaveWrite write, CancellationToken ct = default);

    /// <summary>
    /// Empties the slot at exactly this revision. False when it is at another one, or full and the revision is null. An empty slot is
    /// fine as it is.
    /// </summary>
    Task<bool> DeleteAsync(Guid workId, string subject, string slot, long? revision, CancellationToken ct = default);
}

public sealed record ListSavesQuery(WorkServiceCaller Caller) : IRequest<SavedSlots>;
public sealed record LoadSaveQuery(WorkServiceCaller Caller, string Slot) : IRequest<LoadedSave?>;
public sealed record SaveCommand(WorkServiceCaller Caller, string Slot, JsonElement Data, long? Revision, string SavedBy)
    : IRequest<SavedSlot>;

/// <summary>Always answers null.</summary>
public sealed record DeleteSaveCommand(WorkServiceCaller Caller, string Slot, long? Revision) : IRequest<object?>;

public sealed class WorkSavesHandler(IWorkSaveStore saves, TimeProvider clock) : IRequestHandler<ListSavesQuery, SavedSlots>,
    IRequestHandler<LoadSaveQuery, LoadedSave?>, IRequestHandler<SaveCommand, SavedSlot>, IRequestHandler<DeleteSaveCommand, object?>
{
    public async Task<SavedSlots> Handle(ListSavesQuery request, CancellationToken ct) =>
        new(await saves.ListAsync(request.Caller.WorkId, request.Caller.Subject, ct));

    public async Task<LoadedSave?> Handle(LoadSaveQuery request, CancellationToken ct) =>
        await saves.FindAsync(request.Caller.WorkId, request.Caller.Subject, request.Slot, ct) is { } save
            ? new(save.Slot.Slot, JsonElement.Parse(save.DataJson), save.Slot.Revision, save.Slot.SavedAt, save.Slot.SavedBy) : null;

    public async Task<SavedSlot> Handle(SaveCommand request, CancellationToken ct)
    {
        var (outcome, saved) = await saves.SaveAsync(new SaveWrite(request.Caller.WorkId, request.Caller.Subject, request.Slot,
            request.Data, request.Revision, request.SavedBy, clock.GetUtcNow()), ct);
        return outcome switch
        {
            SaveOutcome.Saved => saved!,
            SaveOutcome.Changed => throw Changed(),
            SaveOutcome.SlotsFull => throw new WorkServiceException(ServiceErrors.Full,
                $"All {WorkSaves.MaxSlots} slots are in use. Delete a save first."),
            _ => throw new WorkServiceException(ServiceErrors.Full,
                "This person's saves of all titles take up as much room as one person has.")
        };
    }

    public async Task<object?> Handle(DeleteSaveCommand request, CancellationToken ct) =>
        await saves.DeleteAsync(request.Caller.WorkId, request.Caller.Subject, request.Slot, request.Revision, ct) ? null : throw Changed();

    private static WorkServiceException Changed() =>
        new(ServiceErrors.Conflict, "The save changed in between. Load it and save again.");
}
