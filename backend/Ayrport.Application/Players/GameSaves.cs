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
/// <see cref="MaxSlots"/> of the player's slots for the game, and either within <see cref="MaxPlayerBytes"/> of everything they
/// saved. <see cref="RequestKey"/> records the request for replays.
/// </summary>
public sealed record SaveWrite(Guid GameId, string Subject, string Slot, string DataJson, Guid Revision,
    DateTimeOffset Now, Guid? ExpectedRevision, int MaxSlots, int MaxPlayerBytes, string? RequestKey,
    string DataSha256, string Precondition);

public enum SaveWriteOutcome { Written, RevisionChanged, SlotLimit, PlayerLimit, WriteConflict }

/// <summary>A player's saved slot, with the title of its game.</summary>
public sealed record MySaveRow(Guid GameId, string GameTitle, string Slot, Guid Revision, DateTimeOffset UpdatedAt,
    string Kind = Publishing.PublicationKinds.Game);

/// <summary>Saves per game and player.</summary>
public interface IGameSaveStore
{
    /// <summary>The player's slots for the game, ordered by slot.</summary>
    Task<IReadOnlyList<StoredSave>> ListAsync(Guid gameId, string subject, CancellationToken ct = default);

    Task<StoredSave?> GetAsync(Guid gameId, string subject, string slot, CancellationToken ct = default);

    /// <summary>Deletes the slot at exactly <paramref name="revision"/>; false when it isn't there at it.</summary>
    Task<bool> DeleteAsync(Guid gameId, string subject, string slot, Guid revision, CancellationToken ct = default);

    Task<SaveMutation?> FindMutationAsync(Guid gameId, string subject, string requestKey,
        CancellationToken ct = default);

    /// <summary>
    /// Writes the slot in one serializable transaction: the revision check, the slot limit and the recorded request
    /// are decided together. A concurrent creation of the slot is <see cref="SaveWriteOutcome.RevisionChanged"/>;
    /// another write conflict is <see cref="SaveWriteOutcome.WriteConflict"/>.
    /// </summary>
    Task<SaveWriteOutcome> WriteAsync(SaveWrite write, CancellationToken ct = default);

    /// <summary>The player's most recently updated slots across games, at most <paramref name="take"/>.</summary>
    Task<IReadOnlyList<MySaveRow>> ListMineAsync(string subject, int take, CancellationToken ct = default);
}

public sealed record SaveSummaryView(string Slot, string Revision, DateTimeOffset UpdatedAt);

public sealed record SaveView([property: JsonConverter(typeof(GameJsonConverter))] JsonElement Data, string Revision, DateTimeOffset UpdatedAt)
{
    public static SaveView Of(StoredSave save)
    {
        using var document = JsonDocument.Parse(save.DataJson);
        return new SaveView(document.RootElement.Clone(), SaveRevisions.Etag(save.Revision), save.UpdatedAt);
    }
}

public sealed record MySaveSummaryView(Guid GameId, string GameTitle, string Slot, string Revision,
    DateTimeOffset UpdatedAt, string Kind = Publishing.PublicationKinds.Game);

public enum GameSaveOutcome
{
    Ok, SignInRequired, NotFound, SaveNotFound, RevisionChanged, PreconditionRequired, SlotLimit, PlayerLimit, KeyReused,
    WriteConflict
}

public sealed record GameSaveResult<T>(GameSaveOutcome Outcome, T? Value = default)
{
    public static GameSaveResult<T> Ok(T value) => new(GameSaveOutcome.Ok, value);

    public static implicit operator GameSaveResult<T>(GameSaveOutcome outcome) => new(outcome);
}

internal static class SaveAccess
{
    /// <summary>The player may play (or preview) the game now; saves follow the game's access.</summary>
    public static async Task<GameSaveOutcome> CheckAsync(GameReadService access, string? subject, Guid gameId,
        bool preview, CancellationToken ct)
    {
        if (subject is null)
            return GameSaveOutcome.SignInRequired;
        var read = await access.ReadAsync(gameId, subject, preview, ct);
        // Studio hosts keep draft reading state only in memory. Never read, overwrite or erase a
        // real bookmark on behalf of a candidate build, even when its editor can also read it live.
        return read.Game is null || preview && read.Game.Kind == "story"
            ? GameSaveOutcome.NotFound
            : GameSaveOutcome.Ok;
    }
}

/// <summary><c>GET /api/games/{gameId}/saves</c>: the player's slots for a game they may play.</summary>
public sealed record ListGameSavesQuery(string? Subject, Guid GameId, bool Preview)
    : IRequest<GameSaveResult<IReadOnlyList<SaveSummaryView>>>;

public sealed class ListGameSavesQueryHandler(GameReadService access, IGameSaveStore saves)
    : IRequestHandler<ListGameSavesQuery, GameSaveResult<IReadOnlyList<SaveSummaryView>>>
{
    public async Task<GameSaveResult<IReadOnlyList<SaveSummaryView>>> Handle(ListGameSavesQuery request,
        CancellationToken cancellationToken)
    {
        var allowed = await SaveAccess.CheckAsync(access, request.Subject, request.GameId, request.Preview,
            cancellationToken);
        if (allowed != GameSaveOutcome.Ok)
            return allowed;
        var rows = await saves.ListAsync(request.GameId, request.Subject!, cancellationToken);
        return GameSaveResult<IReadOnlyList<SaveSummaryView>>.Ok(rows
            .Select(s => new SaveSummaryView(s.Slot, SaveRevisions.Etag(s.Revision), s.UpdatedAt)).ToList());
    }
}

/// <summary><c>GET /api/games/{gameId}/saves/{slot}</c>: one slot of a game the player may play.</summary>
public sealed record GetGameSaveQuery(string? Subject, Guid GameId, bool Preview, string Slot)
    : IRequest<GameSaveResult<SaveView>>;

public sealed class GetGameSaveQueryValidator : AbstractValidator<GetGameSaveQuery>
{
    public GetGameSaveQueryValidator() =>
        RuleFor(x => x.Slot).Must(SaveSlots.IsValid).WithMessage("Invalid save slot.");
}

public sealed class GetGameSaveQueryHandler(GameReadService access, IGameSaveStore saves)
    : IRequestHandler<GetGameSaveQuery, GameSaveResult<SaveView>>
{
    public async Task<GameSaveResult<SaveView>> Handle(GetGameSaveQuery request, CancellationToken cancellationToken)
    {
        var allowed = await SaveAccess.CheckAsync(access, request.Subject, request.GameId, request.Preview,
            cancellationToken);
        if (allowed != GameSaveOutcome.Ok)
            return allowed;
        var save = await saves.GetAsync(request.GameId, request.Subject!, request.Slot, cancellationToken);
        return save is null ? GameSaveOutcome.SaveNotFound : GameSaveResult<SaveView>.Ok(SaveView.Of(save));
    }
}

/// <summary>
/// <c>PUT /api/games/{gameId}/saves/{slot}</c>: writes a slot of a game the player may play. A new slot needs
/// <c>If-None-Match: *</c> and room under the game's ten slots; a change needs <c>If-Match</c> with the current
/// revision. A request key makes a retry safe: the same request again answers the first result, a different one with
/// the same key is refused. <see cref="Data"/> is the JSON as sent (null without a body or data).
/// </summary>
public sealed record PutGameSaveCommand(string? Subject, Guid GameId, bool Preview, string Slot, string? Data,
    string? RequestKey, string IfMatch, string IfNoneMatch) : IRequest<GameSaveResult<SaveSummaryView>>;

public sealed class PutGameSaveCommandValidator : AbstractValidator<PutGameSaveCommand>
{
    public PutGameSaveCommandValidator()
    {
        ClassLevelCascadeMode = CascadeMode.Stop;
        RuleFor(x => x.Slot).Must(SaveSlots.IsValid).WithMessage("Invalid save slot.");
        RuleFor(x => x.Data).NotNull().WithMessage("Save data is required.");
        RuleFor(x => x.Data).Must(data => Encoding.UTF8.GetByteCount(data!) <= SaveSlots.MaxDataBytes)
            .WithProblem(() => new ProblemException("save-too-large", 413, "Save too large", "Save data exceeds 1 MiB."));
        RuleFor(x => x.RequestKey).Must(key => PutGameSaveCommandHandler.Key(key) is not { } trimmed ||
                trimmed.Length <= 128 && !trimmed.Any(char.IsControl))
            .WithMessage("Invalid save request key.");
    }
}

public sealed class PutGameSaveCommandHandler(GameReadService access, IGameSaveStore saves, TimeProvider clock)
    : IRequestHandler<PutGameSaveCommand, GameSaveResult<SaveSummaryView>>
{
    internal static string? Key(string? requestKey) =>
        string.IsNullOrWhiteSpace(requestKey) ? null : requestKey.Trim();

    public async Task<GameSaveResult<SaveSummaryView>> Handle(PutGameSaveCommand request,
        CancellationToken cancellationToken)
    {
        var allowed = await SaveAccess.CheckAsync(access, request.Subject, request.GameId, request.Preview,
            cancellationToken);
        if (allowed != GameSaveOutcome.Ok)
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
                return GameSaveOutcome.RevisionChanged;
        }
        else if (precondition != "*")
            return GameSaveOutcome.PreconditionRequired;

        var dataHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
        GameSaveResult<SaveSummaryView> Replay(SaveMutation prior)
        {
            if (prior.Slot != request.Slot || prior.DataSha256 != dataHash || prior.Precondition != precondition)
                return GameSaveOutcome.KeyReused;
            return GameSaveResult<SaveSummaryView>.Ok(new SaveSummaryView(request.Slot,
                SaveRevisions.Etag(prior.Revision), prior.UpdatedAt));
        }

        if (requestKey is not null &&
            await saves.FindMutationAsync(request.GameId, subject, requestKey, cancellationToken) is { } prior)
            return Replay(prior);

        var written = await saves.WriteAsync(new SaveWrite(request.GameId, subject, request.Slot, data, revision,
            now, expected, SaveSlots.MaxSlots, SaveSlots.MaxPlayerBytes, requestKey, dataHash, precondition), cancellationToken);
        // The original request may have committed after the lookup but before our write lost
        // its race. Read the committed result outside the failed write's transaction.
        if (written != SaveWriteOutcome.Written && requestKey is not null &&
            await saves.FindMutationAsync(request.GameId, subject, requestKey, cancellationToken) is { } winner)
            return Replay(winner);
        return written switch
        {
            SaveWriteOutcome.Written => GameSaveResult<SaveSummaryView>.Ok(new SaveSummaryView(request.Slot,
                SaveRevisions.Etag(revision), now)),
            SaveWriteOutcome.RevisionChanged => GameSaveOutcome.RevisionChanged,
            SaveWriteOutcome.SlotLimit => GameSaveOutcome.SlotLimit,
            SaveWriteOutcome.PlayerLimit => GameSaveOutcome.PlayerLimit,
            _ => GameSaveOutcome.WriteConflict
        };
    }
}

/// <summary>
/// <c>DELETE /api/games/{gameId}/saves/{slot}</c>: deletes a slot of a game the player may play, at the revision
/// <c>If-Match</c> names.
/// </summary>
public sealed record DeleteGameSaveCommand(string? Subject, Guid GameId, bool Preview, string Slot, string IfMatch)
    : IRequest<GameSaveOutcome>;

public sealed class DeleteGameSaveCommandValidator : AbstractValidator<DeleteGameSaveCommand>
{
    public DeleteGameSaveCommandValidator() =>
        RuleFor(x => x.Slot).Must(SaveSlots.IsValid).WithMessage("Invalid save slot.");
}

public sealed class DeleteGameSaveCommandHandler(GameReadService access, IGameSaveStore saves)
    : IRequestHandler<DeleteGameSaveCommand, GameSaveOutcome>
{
    public async Task<GameSaveOutcome> Handle(DeleteGameSaveCommand request, CancellationToken cancellationToken)
    {
        var allowed = await SaveAccess.CheckAsync(access, request.Subject, request.GameId, request.Preview,
            cancellationToken);
        if (allowed != GameSaveOutcome.Ok)
            return allowed;
        if (SaveRevisions.Parse(request.IfMatch) is not { } revision)
            return GameSaveOutcome.PreconditionRequired;
        return await saves.DeleteAsync(request.GameId, request.Subject!, request.Slot, revision, cancellationToken)
            ? GameSaveOutcome.Ok
            : GameSaveOutcome.RevisionChanged;
    }
}

/// <summary>
/// <c>GET /api/me/saves</c>: the player's 500 most recently updated slots across every game, whatever the
/// state of those games.
/// </summary>
public sealed record ListMySavesQuery(string? Subject) : IRequest<IReadOnlyList<MySaveSummaryView>?>;

public sealed class ListMySavesQueryHandler(IGameSaveStore saves)
    : IRequestHandler<ListMySavesQuery, IReadOnlyList<MySaveSummaryView>?>
{
    public async Task<IReadOnlyList<MySaveSummaryView>?> Handle(ListMySavesQuery request,
        CancellationToken cancellationToken)
    {
        if (request.Subject is null)
            return null;
        var rows = await saves.ListMineAsync(request.Subject, 500, cancellationToken);
        return rows.Select(row => new MySaveSummaryView(row.GameId, row.GameTitle, row.Slot,
            SaveRevisions.Etag(row.Revision), row.UpdatedAt, row.Kind)).ToList();
    }
}

/// <summary><c>GET /api/me/saves/{gameId}/{slot}</c>: one of the player's slots, whatever the game's state.</summary>
public sealed record GetMySaveQuery(string? Subject, Guid GameId, string Slot) : IRequest<GameSaveResult<SaveView>>;

public sealed class GetMySaveQueryHandler(IGameSaveStore saves) : IRequestHandler<GetMySaveQuery, GameSaveResult<SaveView>>
{
    public async Task<GameSaveResult<SaveView>> Handle(GetMySaveQuery request, CancellationToken cancellationToken)
    {
        if (request.Subject is null)
            return GameSaveOutcome.SignInRequired;
        var save = await saves.GetAsync(request.GameId, request.Subject, request.Slot, cancellationToken);
        return save is null ? GameSaveOutcome.SaveNotFound : GameSaveResult<SaveView>.Ok(SaveView.Of(save));
    }
}

/// <summary>
/// <c>DELETE /api/me/saves/{gameId}/{slot}</c>: deletes one of the player's slots at the revision
/// <c>If-Match</c> names, whatever the game's state.
/// </summary>
public sealed record DeleteMySaveCommand(string? Subject, Guid GameId, string Slot, string IfMatch)
    : IRequest<GameSaveOutcome>;

public sealed class DeleteMySaveCommandHandler(IGameSaveStore saves) : IRequestHandler<DeleteMySaveCommand, GameSaveOutcome>
{
    public async Task<GameSaveOutcome> Handle(DeleteMySaveCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is null)
            return GameSaveOutcome.SignInRequired;
        if (SaveRevisions.Parse(request.IfMatch) is not { } revision)
            return GameSaveOutcome.PreconditionRequired;
        return await saves.DeleteAsync(request.GameId, request.Subject, request.Slot, revision, cancellationToken)
            ? GameSaveOutcome.Ok
            : GameSaveOutcome.RevisionChanged;
    }
}
