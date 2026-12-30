using System.Data;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Works;

public static class WorkDrafts
{
    /// <summary>The text of a long story with all its scenes is far smaller.</summary>
    public const int MaxBytes = 2 * 1024 * 1024;
    public const int MaxFiles = 1000;
    public const long MaxFileBytes = 32 * 1024 * 1024;

    /// <summary>
    /// How long a file is kept that no draft uses: one that was just uploaded waits for its draft, and one whose draft became
    /// a version needn't be sent again when writing goes on.
    /// </summary>
    public static readonly TimeSpan FileGrace = TimeSpan.FromHours(1);

    public static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    /// <summary>Game projects are an explicit server capability.</summary>
    public static bool Has(string kind, bool projects) => kind == PublicationKinds.Game ? projects : PublicationKinds.IsKind(kind);
}

/// <summary>
/// What the editors of a title are writing and no version has yet. A title has one, which they share. The Studio made
/// <paramref name="Content"/> and reads it again: the server only keeps it. <paramref name="ReleaseId"/> is the version it
/// started from. <paramref name="Files"/> lists the hashes this draft retains, excluding unreferenced uploads and
/// files kept only by older versions.
/// </summary>
public sealed record WorkDraft(JsonElement Content, Guid? ReleaseId, Guid Revision, DateTimeOffset UpdatedAt,
    string? ReleaseRevision, string[] Files);

/// <summary>The current counter is independent of the one saved with the draft. Even a title without a draft has one.</summary>
public sealed record DraftSnapshot(WorkDraft? Draft, long ReleaseRevision);

public sealed record DraftState(Guid? Revision, int Bytes, long ReleaseRevision)
{
    public bool Matches(Guid? revision, long? releaseRevision) =>
        Revision == revision && (releaseRevision is null || ReleaseRevision == releaseRevision);
}

public sealed record SavedDraft(Guid Revision, DateTimeOffset UpdatedAt);

public sealed record NewDraft(Guid GameId, string Content, int Bytes, Guid? ReleaseId, Guid Revision,
    DateTimeOffset UpdatedAt, long ReleaseRevision);

/// <summary>A picture or sound of a story's draft.</summary>
public sealed record DraftFile(Guid Id, long Bytes);

public interface IDraftStore
{
    Task<DraftSnapshot?> FindAsync(Guid gameId, CancellationToken ct = default);

    /// <summary>
    /// Holds the workspace's quota lock and the title until the current transaction ends. False when the title is gone.
    /// </summary>
    Task<bool> LockAsync(string workspaceId, Guid gameId, CancellationToken ct = default);

    /// <summary>Whether this version of the title is still here.</summary>
    Task<bool> HasVersionAsync(Guid gameId, Guid releaseId, CancellationToken ct = default);

    /// <summary>Whether the draft started from this version.</summary>
    Task<bool> StartedFromAsync(Guid gameId, Guid releaseId, CancellationToken ct = default);

    /// <summary>The draft's revision and size and the title's release counter. Call it under the lock before a change.</summary>
    Task<DraftState> StateAsync(Guid gameId, CancellationToken ct = default);

    Task SaveAsync(NewDraft draft, CancellationToken ct = default);

    /// <summary>
    /// Keeps these files for as long as the draft names them, and the title's others until <paramref name="until"/>. False when
    /// one of these isn't here.
    /// </summary>
    Task<bool> KeepFilesAsync(Guid gameId, IReadOnlyCollection<string> files, DateTimeOffset now, DateTimeOffset until,
        CancellationToken ct = default);

    Task DeleteAsync(Guid gameId, CancellationToken ct = default);

    Task<DraftFile?> FileAsync(Guid gameId, string sha256, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Whether the file is here already. One that no draft names is kept until <paramref name="until"/>.</summary>
    Task<bool> RenewFileAsync(Guid gameId, string sha256, DateTimeOffset now, DateTimeOffset until, CancellationToken ct = default);

    /// <summary>A file that is on its way. It counts as storage at once.</summary>
    Task AddFileAsync(Guid gameId, string sha256, DraftFile file, DateTimeOffset until, CancellationToken ct = default);

    /// <summary>The file is stored. False when it was given up in the meantime.</summary>
    Task<bool> StoredAsync(Guid id, CancellationToken ct = default);

    /// <summary>A file that nobody needs from then on.</summary>
    Task ExpireFileAsync(Guid id, DateTimeOffset at, CancellationToken ct = default);
}

public enum DraftFileSave { Saved, TooLarge, Different }

/// <summary>Where the files of drafts are.</summary>
public interface IDraftFiles
{
    bool Enabled { get; }

    /// <summary>Streams the upload to storage and compares it with what was announced.</summary>
    Task<DraftFileSave> SaveAsync(Guid id, Stream content, long bytes, string sha256, CancellationToken ct = default);

    Task CopyAsync(Guid id, Stream destination, CancellationToken ct = default);

    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

public enum DraftOutcome { Ok, NotFound, Conflict, FilesMissing, Invalid, TooLarge, StorageFull, Unavailable }

public sealed record DraftResult<T>(DraftOutcome Outcome, T? Value = default)
{
    public static implicit operator DraftResult<T>(DraftOutcome outcome) => new(outcome);
}

/// <summary>Who may write a title's draft: its editors, also while the workspace can't publish or the title is hidden.</summary>
public sealed class DraftAccess(IStudioGameStore games, IWorkspaceMemberships memberships, IDraftStore drafts, ProjectOptions projects)
{
    public async Task<IEditableGame?> OpenAsync(string workspaceId, Guid gameId, string? subject, CancellationToken ct) =>
        await StudioAccess.IsEditorAsync(memberships, workspaceId, subject, ct) &&
        await games.FindAsync(gameId, edit: false, ct) is { } game && game.WorkspaceId == workspaceId &&
        WorkDrafts.Has(game.Kind, projects.Enabled) ? game : null;

    // OpenAsync keeps strangers out of the lock queue. The title lock rechecks ownership and retirement,
    // but an editor may also have lost their role while waiting for either lock.
    public async Task<bool> LockForEditAsync(string workspaceId, Guid gameId, string? subject, CancellationToken ct) =>
        await drafts.LockAsync(workspaceId, gameId, ct) &&
        await StudioAccess.IsEditorAsync(memberships, workspaceId, subject, ct);
}

/// <summary><c>GET /api/workspaces/{workspaceId}/games/{gameId}/draft</c>: the draft and release counter in one read.</summary>
public sealed record GetDraftQuery(string? Subject, string WorkspaceId, Guid GameId) : IRequest<DraftSnapshot?>;

public sealed class GetDraftQueryHandler(DraftAccess access, IDraftStore drafts)
    : IRequestHandler<GetDraftQuery, DraftSnapshot?>
{
    public async Task<DraftSnapshot?> Handle(GetDraftQuery request, CancellationToken cancellationToken) =>
        await access.OpenAsync(request.WorkspaceId, request.GameId, request.Subject, cancellationToken) is null
            ? null
            : await drafts.FindAsync(request.GameId, cancellationToken);
}

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/games/{gameId}/draft</c>: keeps what is being written.
/// <paramref name="Revision"/> is the one that the editor read or saved last, or null when there was no draft, so nobody
/// writes over somebody else's words. A story names the pictures and sounds that <paramref name="ReleaseId"/> doesn't have in
/// <paramref name="Files"/>, by their SHA-256.
/// </summary>
public sealed record SaveDraftCommand(string? Subject, string WorkspaceId, Guid GameId, JsonElement Content,
    Guid? ReleaseId, Guid? Revision, IReadOnlyList<string>? Files, long? ReleaseRevision = null)
    : IRequest<DraftResult<SavedDraft>>;

public sealed class SaveDraftCommandValidator : AbstractValidator<SaveDraftCommand>
{
    public SaveDraftCommandValidator()
    {
        RuleFor(x => x.Content).Must(content => content.ValueKind == JsonValueKind.Object)
            .WithMessage("Send the draft as a JSON object in content.");
        RuleFor(x => x.Files).Must(files => files is null ||
                files.Count <= WorkDrafts.MaxFiles && files.All(WorkDrafts.IsSha256))
            .WithMessage($"Name up to {WorkDrafts.MaxFiles} files by their SHA-256.");
    }
}

public sealed class SaveDraftCommandHandler(DraftAccess access, IDraftStore drafts, IEditionStore editions, IWorkspaceAssetStore assets,
    IWorkspaceEntitlements entitlements, IUnitOfWork unitOfWork, TimeProvider clock)
    : IRequestHandler<SaveDraftCommand, DraftResult<SavedDraft>>
{
    public async Task<DraftResult<SavedDraft>> Handle(SaveDraftCommand request, CancellationToken cancellationToken)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.GameId, request.Subject, cancellationToken) is not { } title)
            return DraftOutcome.NotFound;
        var content = request.Content.GetRawText();
        var bytes = Encoding.UTF8.GetByteCount(content);
        if (bytes > WorkDrafts.MaxBytes) return DraftOutcome.TooLarge;

        await using var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken);
        if (!await access.LockForEditAsync(request.WorkspaceId, request.GameId, request.Subject, cancellationToken))
            return DraftOutcome.NotFound;
        var current = await drafts.StateAsync(request.GameId, cancellationToken);
        if (!current.Matches(request.Revision, request.ReleaseRevision)) return DraftOutcome.Conflict;
        var files = request.Files;
        if (title.Kind == PublicationKinds.Game)
        {
            if (request.ReleaseRevision is null || !GameProject.Valid(request.Content)) return DraftOutcome.Invalid;
            if (current.Revision != null && (await drafts.FindAsync(request.GameId, cancellationToken))?.Draft is { } previous)
            {
                if (!GameProject.Valid(previous.Content)) return DraftOutcome.Conflict;
                if (ArtifactProject.IsArtifact(previous.Content) != ArtifactProject.IsArtifact(request.Content))
                    return DraftOutcome.Conflict;
                // An older project editor may omit the field. Only an explicit empty list removes all attachments.
                files ??= previous.Files;
            }
            if (ArtifactProject.IsArtifact(request.Content) && !ArtifactProject.MatchesFiles(request.Content, files ?? []))
                return DraftOutcome.Invalid;
        }
        // Library deletion takes this same workspace lock. Reject a missing or substituted source
        // before committing any of the draft's files, including on a retry after a competing deletion.
        if (title.Kind == PublicationKinds.Story && !await assets.StorySourcesAvailableAsync(request.WorkspaceId,
                request.Content, files ?? [], cancellationToken)) return DraftOutcome.FilesMissing;
        // A workspace that is full can still correct and shorten what it has.
        var growth = bytes - current.Bytes;
        if (growth > 0)
        {
            var limits = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
            if (!await editions.FitsAsync(request.WorkspaceId, growth, limits?.Limit("retained_bytes_mb"), cancellationToken))
                return DraftOutcome.StorageFull;
        }
        // A story's draft takes the pictures and sounds that it doesn't name from the version it started from.
        if (request.ReleaseId is { } version && !await drafts.HasVersionAsync(request.GameId, version, cancellationToken))
            return DraftOutcome.FilesMissing;
        var now = clock.GetUtcNow();
        if (!await drafts.KeepFilesAsync(request.GameId, [.. (files ?? []).Distinct()], now,
                now + WorkDrafts.FileGrace, cancellationToken)) return DraftOutcome.FilesMissing;
        var draft = new NewDraft(request.GameId, content, bytes, request.ReleaseId, Guid.NewGuid(), now,
            current.ReleaseRevision);
        await drafts.SaveAsync(draft, cancellationToken);
        await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        return new(DraftOutcome.Ok, new SavedDraft(draft.Revision, now));
    }
}

/// <summary>
/// <c>DELETE /api/workspaces/{workspaceId}/games/{gameId}/draft?revision=</c>: a version has it now, or its writer gave it up.
/// </summary>
public sealed record DeleteDraftCommand(string? Subject, string WorkspaceId, Guid GameId, Guid? Revision,
    long? ReleaseRevision = null) : IRequest<DraftOutcome>;

public sealed class DeleteDraftCommandHandler(DraftAccess access, IDraftStore drafts, IUnitOfWork unitOfWork,
    TimeProvider clock) : IRequestHandler<DeleteDraftCommand, DraftOutcome>
{
    public async Task<DraftOutcome> Handle(DeleteDraftCommand request, CancellationToken cancellationToken)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.GameId, request.Subject, cancellationToken) is not { } title)
            return DraftOutcome.NotFound;
        await using var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken);
        if (!await access.LockForEditAsync(request.WorkspaceId, request.GameId, request.Subject, cancellationToken))
            return DraftOutcome.NotFound;
        var current = await drafts.StateAsync(request.GameId, cancellationToken);
        if (title.Kind == PublicationKinds.Game && (request.ReleaseRevision is null ||
            (await drafts.FindAsync(request.GameId, cancellationToken))?.Draft is { } previous && !GameProject.Valid(previous.Content)))
            return DraftOutcome.Conflict;
        // Older clients can repeat a delete after losing its response.
        if (current.Revision is null && request.ReleaseRevision is null) return DraftOutcome.Ok;
        if (!current.Matches(request.Revision, request.ReleaseRevision)) return DraftOutcome.Conflict;
        if (current.Revision is null) return DraftOutcome.Ok;
        var now = clock.GetUtcNow();
        await drafts.KeepFilesAsync(request.GameId, [], now, now + WorkDrafts.FileGrace, cancellationToken);
        await drafts.DeleteAsync(request.GameId, cancellationToken);
        await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        return DraftOutcome.Ok;
    }
}

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/games/{gameId}/draft/files/{sha256}</c>: a picture or sound of a story's draft, before
/// the draft names it. Sending one again that is still here changes nothing.
/// </summary>
public sealed record SaveDraftFileCommand(string? Subject, string WorkspaceId, Guid GameId, string Sha256,
    long? Bytes, Stream Content) : IRequest<DraftOutcome>;

public sealed class SaveDraftFileCommandHandler(DraftAccess access, IDraftStore drafts, IDraftFiles files,
    IEditionStore editions, IWorkspaceEntitlements entitlements, IUnitOfWork unitOfWork, TimeProvider clock)
    : IRequestHandler<SaveDraftFileCommand, DraftOutcome>
{
    public async Task<DraftOutcome> Handle(SaveDraftFileCommand request, CancellationToken cancellationToken)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.GameId, request.Subject, cancellationToken)
            is not { Kind: PublicationKinds.Story or PublicationKinds.Game }) return DraftOutcome.NotFound;
        if (!files.Enabled) return DraftOutcome.Unavailable;
        if (request.Bytes is not > 0 || !WorkDrafts.IsSha256(request.Sha256)) return DraftOutcome.Invalid;
        if (request.Bytes > WorkDrafts.MaxFileBytes) return DraftOutcome.TooLarge;
        var file = new DraftFile(Guid.NewGuid(), request.Bytes.Value);
        await using (var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken))
        {
            if (!await access.LockForEditAsync(request.WorkspaceId, request.GameId, request.Subject, cancellationToken))
                return DraftOutcome.NotFound;
            var now = clock.GetUtcNow();
            if (await drafts.RenewFileAsync(request.GameId, request.Sha256, now, now + WorkDrafts.FileGrace, cancellationToken))
            {
                await transaction.CommitAsync(SaveConflict.None, cancellationToken);
                return DraftOutcome.Ok;
            }
            var limits = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
            if (!await editions.FitsAsync(request.WorkspaceId, file.Bytes, limits?.Limit("retained_bytes_mb"), cancellationToken))
                return DraftOutcome.StorageFull;
            await drafts.AddFileAsync(request.GameId, request.Sha256, file, now + WorkDrafts.FileGrace, cancellationToken);
            await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        }
        var saved = false;
        try
        {
            var outcome = await files.SaveAsync(file.Id, request.Content, file.Bytes, request.Sha256, cancellationToken);
            saved = outcome == DraftFileSave.Saved && await drafts.StoredAsync(file.Id, CancellationToken.None);
            return outcome switch
            {
                DraftFileSave.Saved => saved ? DraftOutcome.Ok : DraftOutcome.NotFound,
                DraftFileSave.TooLarge => DraftOutcome.TooLarge,
                _ => DraftOutcome.Invalid
            };
        }
        finally
        {
            // Also when the browser went away: what arrived of it is removed with its row.
            if (!saved) await drafts.ExpireFileAsync(file.Id, clock.GetUtcNow(), CancellationToken.None);
        }
    }
}

/// <summary><c>GET /api/workspaces/{workspaceId}/games/{gameId}/draft/files/{sha256}</c>, for the title's editors.</summary>
public sealed record ReadDraftFileQuery(string? Subject, string WorkspaceId, Guid GameId, string Sha256)
    : IRequest<DraftFile?>;

public sealed class ReadDraftFileQueryHandler(DraftAccess access, IDraftStore drafts, IDraftFiles files, TimeProvider clock)
    : IRequestHandler<ReadDraftFileQuery, DraftFile?>
{
    public async Task<DraftFile?> Handle(ReadDraftFileQuery request, CancellationToken cancellationToken) =>
        files.Enabled &&
        await access.OpenAsync(request.WorkspaceId, request.GameId, request.Subject, cancellationToken) is not null
            ? await drafts.FileAsync(request.GameId, request.Sha256, clock.GetUtcNow(), cancellationToken) : null;
}
