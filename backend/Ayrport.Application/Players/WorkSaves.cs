using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using FluentValidation;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Handlers;
using MediatR;

namespace Ayrport.Application.Players;

/// <summary>Save revisions travel as strong ETags: the revision's 32 hex digits in quotes.</summary>
public static class SaveRevisions
{
    public static string Etag(Guid revision) => '"' + revision.ToString("N") + '"';

    /// <summary>The revision an ETag names; null when it isn't one.</summary>
    public static Guid? Parse(string value) => value.Length == 34 && value[0] == '"' && value[^1] == '"' &&
        Guid.TryParseExact(value[1..^1], "N", out var revision) ? revision : null;
}

public static partial class SaveSlots
{
    public const int MaxSlots = 10;
    public const int MaxDataBytes = 1024 * 1024;

    /// <summary>
    /// What one player's saves of all titles take up in the database. Without it one account could fill ten slots of every title
    /// there is, and with a few more the disk that everything else needs.
    /// </summary>
    public const int MaxPlayerBytes = 100 * 1024 * 1024;

    public static bool IsValid(string? slot) => slot is not null && Pattern().IsMatch(slot);

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

public sealed record StoredSave(string Slot, Guid Revision, DateTimeOffset UpdatedAt, string DataJson);

/// <summary>A recorded save request: what a retried write with the same request key must repeat exactly.</summary>
public sealed record SaveMutation(string Slot, string DataSha256, string Precondition, Guid Revision,
    DateTimeOffset UpdatedAt);

/// <summary>
/// One write of a slot: replacing <see cref="ExpectedRevision"/>, or creating the slot when that is null, within
/// <see cref="MaxSlots"/> of the player's slots for the work, and either within <see cref="MaxPlayerBytes"/> of everything they
/// saved. <see cref="RequestKey"/> records the request for replays.
/// </summary>
public sealed record SaveWrite(Guid WorkId, string Subject, string Slot, string DataJson, Guid Revision,
    DateTimeOffset Now, Guid? ExpectedRevision, int MaxSlots, int MaxPlayerBytes, string? RequestKey,
    string DataSha256, string Precondition);

public enum SaveWriteOutcome { Written, RevisionChanged, SlotLimit, PlayerLimit, WriteConflict }

/// <summary>A player's saved slot, with the title of its work.</summary>
public sealed record MySaveRow(Guid WorkId, string WorkTitle, string Slot, Guid Revision, DateTimeOffset UpdatedAt);

/// <summary>Saves per work and player.</summary>
public interface IWorkSaveStore
{
    /// <summary>The player's slots for the work, ordered by slot.</summary>
    Task<IReadOnlyList<StoredSave>> ListAsync(Guid workId, string subject, CancellationToken ct = default);

    Task<StoredSave?> GetAsync(Guid workId, string subject, string slot, CancellationToken ct = default);

    /// <summary>Deletes the slot at exactly <paramref name="revision"/>; false when it isn't there at it.</summary>
    Task<bool> DeleteAsync(Guid workId, string subject, string slot, Guid revision, CancellationToken ct = default);

    Task<SaveMutation?> FindMutationAsync(Guid workId, string subject, string requestKey,
        CancellationToken ct = default);

    /// <summary>
    /// Writes the slot in one serializable transaction: the revision check, the slot limit and the recorded request
    /// are decided together. A concurrent creation of the slot is <see cref="SaveWriteOutcome.RevisionChanged"/>;
    /// another write conflict is <see cref="SaveWriteOutcome.WriteConflict"/>.
    /// </summary>
    Task<SaveWriteOutcome> WriteAsync(SaveWrite write, CancellationToken ct = default);

    /// <summary>The player's most recently updated slots across works, at most <paramref name="take"/>.</summary>
    Task<IReadOnlyList<MySaveRow>> ListMineAsync(string subject, int take, CancellationToken ct = default);
}

public sealed record SaveSummaryView(string Slot, string Revision, DateTimeOffset UpdatedAt);

public sealed record SaveView([property: JsonConverter(typeof(WorkJsonConverter))] JsonElement Data, string Revision, DateTimeOffset UpdatedAt)
{
    public static SaveView Of(StoredSave save)
    {
        using var document = JsonDocument.Parse(save.DataJson);
        return new SaveView(document.RootElement.Clone(), SaveRevisions.Etag(save.Revision), save.UpdatedAt);
    }
}

public sealed record MySaveSummaryView(Guid WorkId, string WorkTitle, string Slot, string Revision,
    DateTimeOffset UpdatedAt);

public enum WorkSaveOutcome
{
    Ok, SignInRequired, NotFound, SaveNotFound, RevisionChanged, PreconditionRequired, SlotLimit, PlayerLimit, KeyReused,
    WriteConflict
}

public sealed record WorkSaveResult<T>(WorkSaveOutcome Outcome, T? Value = default)
{
    public static WorkSaveResult<T> Ok(T value) => new(WorkSaveOutcome.Ok, value);

    public static implicit operator WorkSaveResult<T>(WorkSaveOutcome outcome) => new(outcome);
}

internal static class SaveAccess
{
    /// <summary>The player may play (or preview) the work now; saves follow the work's access.</summary>
    public static async Task<WorkSaveOutcome> CheckAsync(WorkReadService access, string? subject, Guid workId,
        bool preview, CancellationToken ct)
    {
        if (subject is null)
            return WorkSaveOutcome.SignInRequired;
        var read = await access.ReadAsync(workId, subject, preview, ct);
        return read.Work is null ? WorkSaveOutcome.NotFound : WorkSaveOutcome.Ok;
    }
}

/// <summary><c>GET /api/works/{workId}/saves</c>: the player's slots for a work they may play.</summary>
public sealed record ListWorkSavesQuery(string? Subject, Guid WorkId, bool Preview)
    : IRequest<WorkSaveResult<IReadOnlyList<SaveSummaryView>>>;

public sealed class ListWorkSavesQueryHandler(WorkReadService access, IWorkSaveStore saves)
    : IRequestHandler<ListWorkSavesQuery, WorkSaveResult<IReadOnlyList<SaveSummaryView>>>
{
    public async Task<WorkSaveResult<IReadOnlyList<SaveSummaryView>>> Handle(ListWorkSavesQuery request,
        CancellationToken cancellationToken)
    {
        var allowed = await SaveAccess.CheckAsync(access, request.Subject, request.WorkId, request.Preview,
            cancellationToken);
        if (allowed != WorkSaveOutcome.Ok)
            return allowed;
        var rows = await saves.ListAsync(request.WorkId, request.Subject!, cancellationToken);
        return WorkSaveResult<IReadOnlyList<SaveSummaryView>>.Ok(rows
            .Select(s => new SaveSummaryView(s.Slot, SaveRevisions.Etag(s.Revision), s.UpdatedAt)).ToList());
    }
}

/// <summary><c>GET /api/works/{workId}/saves/{slot}</c>: one slot of a work the player may play.</summary>
public sealed record GetWorkSaveQuery(string? Subject, Guid WorkId, bool Preview, string Slot)
    : IRequest<WorkSaveResult<SaveView>>;

public sealed class GetWorkSaveQueryValidator : AbstractValidator<GetWorkSaveQuery>
{
    public GetWorkSaveQueryValidator() =>
        RuleFor(x => x.Slot).Must(SaveSlots.IsValid).WithMessage("Invalid save slot.");
}

public sealed class GetWorkSaveQueryHandler(WorkReadService access, IWorkSaveStore saves)
    : IRequestHandler<GetWorkSaveQuery, WorkSaveResult<SaveView>>
{
    public async Task<WorkSaveResult<SaveView>> Handle(GetWorkSaveQuery request, CancellationToken cancellationToken)
    {
        var allowed = await SaveAccess.CheckAsync(access, request.Subject, request.WorkId, request.Preview,
            cancellationToken);
        if (allowed != WorkSaveOutcome.Ok)
            return allowed;
        var save = await saves.GetAsync(request.WorkId, request.Subject!, request.Slot, cancellationToken);
        return save is null ? WorkSaveOutcome.SaveNotFound : WorkSaveResult<SaveView>.Ok(SaveView.Of(save));
    }
}

/// <summary>
/// <c>PUT /api/works/{workId}/saves/{slot}</c>: writes a slot of a work the player may play. A new slot needs
/// <c>If-None-Match: *</c> and room under the work's ten slots; a change needs <c>If-Match</c> with the current
/// revision. A request key makes a retry safe: the same request again answers the first result, a different one with
/// the same key is refused. <see cref="Data"/> is the JSON as sent (null without a body or data).
/// </summary>
public sealed record PutWorkSaveCommand(string? Subject, Guid WorkId, bool Preview, string Slot, string? Data,
    string? RequestKey, string IfMatch, string IfNoneMatch) : IRequest<WorkSaveResult<SaveSummaryView>>;

public sealed class PutWorkSaveCommandValidator : AbstractValidator<PutWorkSaveCommand>
{
    public PutWorkSaveCommandValidator()
    {
        ClassLevelCascadeMode = CascadeMode.Stop;
        RuleFor(x => x.Slot).Must(SaveSlots.IsValid).WithMessage("Invalid save slot.");
        RuleFor(x => x.Data).NotNull().WithMessage("Save data is required.");
        RuleFor(x => x.Data).Must(data => Encoding.UTF8.GetByteCount(data!) <= SaveSlots.MaxDataBytes)
            .WithProblem(() => new ProblemException("save-too-large", 413, "Save too large", "Save data exceeds 1 MiB."));
        RuleFor(x => x.RequestKey).Must(key => PutWorkSaveCommandHandler.Key(key) is not { } trimmed ||
                trimmed.Length <= 128 && !trimmed.Any(char.IsControl))
            .WithMessage("Invalid save request key.");
    }
}

public sealed class PutWorkSaveCommandHandler(WorkReadService access, IWorkSaveStore saves, TimeProvider clock)
    : IRequestHandler<PutWorkSaveCommand, WorkSaveResult<SaveSummaryView>>
{
    internal static string? Key(string? requestKey) =>
        string.IsNullOrWhiteSpace(requestKey) ? null : requestKey.Trim();

    public async Task<WorkSaveResult<SaveSummaryView>> Handle(PutWorkSaveCommand request,
        CancellationToken cancellationToken)
    {
        var allowed = await SaveAccess.CheckAsync(access, request.Subject, request.WorkId, request.Preview,
            cancellationToken);
        if (allowed != WorkSaveOutcome.Ok)
            return allowed;
        var subject = request.Subject!;
        var data = request.Data!;
        var requestKey = Key(request.RequestKey);
        var now = clock.GetUtcNow();
        var revision = Guid.NewGuid();
        var precondition = string.IsNullOrEmpty(request.IfMatch) ? request.IfNoneMatch : request.IfMatch;
        // Validate the header before matching a stored value. Only If-None-Match accepts a star
        // and only If-Match accepts a revision, even on a retry.
        Guid? expected = null;
        if (!string.IsNullOrEmpty(request.IfMatch))
        {
            expected = SaveRevisions.Parse(request.IfMatch);
            if (expected is null)
                return WorkSaveOutcome.RevisionChanged;
        }
        else if (precondition != "*")
            return WorkSaveOutcome.PreconditionRequired;

        var dataHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
        WorkSaveResult<SaveSummaryView> Replay(SaveMutation prior)
        {
            if (prior.Slot != request.Slot || prior.DataSha256 != dataHash || prior.Precondition != precondition)
                return WorkSaveOutcome.KeyReused;
            return WorkSaveResult<SaveSummaryView>.Ok(new SaveSummaryView(request.Slot,
                SaveRevisions.Etag(prior.Revision), prior.UpdatedAt));
        }

        if (requestKey is not null &&
            await saves.FindMutationAsync(request.WorkId, subject, requestKey, cancellationToken) is { } prior)
            return Replay(prior);

        var written = await saves.WriteAsync(new SaveWrite(request.WorkId, subject, request.Slot, data, revision,
            now, expected, SaveSlots.MaxSlots, SaveSlots.MaxPlayerBytes, requestKey, dataHash, precondition), cancellationToken);
        // The original request may have committed after the lookup but before our write lost
        // its race. Read the committed result outside the failed write's transaction.
        if (written != SaveWriteOutcome.Written && requestKey is not null &&
            await saves.FindMutationAsync(request.WorkId, subject, requestKey, cancellationToken) is { } winner)
            return Replay(winner);
        return written switch
        {
            SaveWriteOutcome.Written => WorkSaveResult<SaveSummaryView>.Ok(new SaveSummaryView(request.Slot,
                SaveRevisions.Etag(revision), now)),
            SaveWriteOutcome.RevisionChanged => WorkSaveOutcome.RevisionChanged,
            SaveWriteOutcome.SlotLimit => WorkSaveOutcome.SlotLimit,
            SaveWriteOutcome.PlayerLimit => WorkSaveOutcome.PlayerLimit,
            _ => WorkSaveOutcome.WriteConflict
        };
    }
}

/// <summary>
/// <c>DELETE /api/works/{workId}/saves/{slot}</c>: deletes a slot of a work the player may play, at the revision
/// <c>If-Match</c> names.
/// </summary>
public sealed record DeleteWorkSaveCommand(string? Subject, Guid WorkId, bool Preview, string Slot, string IfMatch)
    : IRequest<WorkSaveOutcome>;

public sealed class DeleteWorkSaveCommandValidator : AbstractValidator<DeleteWorkSaveCommand>
{
    public DeleteWorkSaveCommandValidator() =>
        RuleFor(x => x.Slot).Must(SaveSlots.IsValid).WithMessage("Invalid save slot.");
}

public sealed class DeleteWorkSaveCommandHandler(WorkReadService access, IWorkSaveStore saves)
    : IRequestHandler<DeleteWorkSaveCommand, WorkSaveOutcome>
{
    public async Task<WorkSaveOutcome> Handle(DeleteWorkSaveCommand request, CancellationToken cancellationToken)
    {
        var allowed = await SaveAccess.CheckAsync(access, request.Subject, request.WorkId, request.Preview,
            cancellationToken);
        if (allowed != WorkSaveOutcome.Ok)
            return allowed;
        if (SaveRevisions.Parse(request.IfMatch) is not { } revision)
            return WorkSaveOutcome.PreconditionRequired;
        return await saves.DeleteAsync(request.WorkId, request.Subject!, request.Slot, revision, cancellationToken)
            ? WorkSaveOutcome.Ok
            : WorkSaveOutcome.RevisionChanged;
    }
}

/// <summary>
/// <c>GET /api/me/saves</c>: the player's 500 most recently updated slots across every work, whatever the
/// state of those works.
/// </summary>
public sealed record ListMySavesQuery(string? Subject) : IRequest<IReadOnlyList<MySaveSummaryView>?>;

public sealed class ListMySavesQueryHandler(IWorkSaveStore saves)
    : IRequestHandler<ListMySavesQuery, IReadOnlyList<MySaveSummaryView>?>
{
    public async Task<IReadOnlyList<MySaveSummaryView>?> Handle(ListMySavesQuery request,
        CancellationToken cancellationToken)
    {
        if (request.Subject is null)
            return null;
        var rows = await saves.ListMineAsync(request.Subject, 500, cancellationToken);
        return rows.Select(row => new MySaveSummaryView(row.WorkId, row.WorkTitle, row.Slot,
            SaveRevisions.Etag(row.Revision), row.UpdatedAt)).ToList();
    }
}

/// <summary><c>GET /api/me/saves/{workId}/{slot}</c>: one of the player's slots, whatever the work's state.</summary>
public sealed record GetMySaveQuery(string? Subject, Guid WorkId, string Slot) : IRequest<WorkSaveResult<SaveView>>;

public sealed class GetMySaveQueryHandler(IWorkSaveStore saves) : IRequestHandler<GetMySaveQuery, WorkSaveResult<SaveView>>
{
    public async Task<WorkSaveResult<SaveView>> Handle(GetMySaveQuery request, CancellationToken cancellationToken)
    {
        if (request.Subject is null)
            return WorkSaveOutcome.SignInRequired;
        var save = await saves.GetAsync(request.WorkId, request.Subject, request.Slot, cancellationToken);
        return save is null ? WorkSaveOutcome.SaveNotFound : WorkSaveResult<SaveView>.Ok(SaveView.Of(save));
    }
}

/// <summary>
/// <c>DELETE /api/me/saves/{workId}/{slot}</c>: deletes one of the player's slots at the revision
/// <c>If-Match</c> names, whatever the work's state.
/// </summary>
public sealed record DeleteMySaveCommand(string? Subject, Guid WorkId, string Slot, string IfMatch)
    : IRequest<WorkSaveOutcome>;

public sealed class DeleteMySaveCommandHandler(IWorkSaveStore saves) : IRequestHandler<DeleteMySaveCommand, WorkSaveOutcome>
{
    public async Task<WorkSaveOutcome> Handle(DeleteMySaveCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is null)
            return WorkSaveOutcome.SignInRequired;
        if (SaveRevisions.Parse(request.IfMatch) is not { } revision)
            return WorkSaveOutcome.PreconditionRequired;
        return await saves.DeleteAsync(request.WorkId, request.Subject, request.Slot, revision, cancellationToken)
            ? WorkSaveOutcome.Ok
            : WorkSaveOutcome.RevisionChanged;
    }
}
