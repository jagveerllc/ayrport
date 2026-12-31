using System.Collections.Concurrent;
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

public interface IProjectQuota
{
    Task<bool> FitsAsync(string workspaceId, long bytes, int? limitMb, CancellationToken ct = default);
}

public static class WorkDrafts
{
    /// <summary>Upper bound on the serialized project document.</summary>
    public const int MaxBytes = 2 * 1024 * 1024;
    public const int MaxFiles = 1000;
    public const long MaxFileBytes = 64 * 1024 * 1024;

    /// <summary>
    /// How long a file is kept that no draft uses: one that was just uploaded waits for its draft, and one whose draft became
    /// a version needn't be sent again when writing goes on.
    /// </summary>
    public static readonly TimeSpan FileGrace = TimeSpan.FromHours(1);

    /// <summary>
    /// The same for what an AI model made, and for the picture that it took the place of, so that somebody can choose, and change their
    /// mind, on another day.
    /// </summary>
    public static readonly TimeSpan MadeGrace = TimeSpan.FromDays(7);

    public static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

/// <summary>
/// What the editors of a title are writing (<see cref="WorkProject"/>). A title has one draft, which they share.
/// <paramref name="ReleaseId"/> is the version it started from or became. <paramref name="Files"/> lists the hashes this draft retains, excluding unreferenced uploads and
/// files kept only by older versions.
/// </summary>
public sealed record WorkDraft(JsonElement Content, Guid? ReleaseId, Guid Revision, DateTimeOffset UpdatedAt,
    string? ReleaseRevision, string[] Files);

/// <summary>The current counter is independent of the one saved with the draft. Even a title without a draft has one.</summary>
public sealed record DraftSnapshot(WorkDraft? Draft, long ReleaseRevision);

/// <param name="SavedAgainst">The counter when the draft was saved. Behind the current one, it knows nothing of a version since.</param>
public sealed record DraftState(Guid? Revision, int Bytes, long ReleaseRevision, long? SavedAgainst)
{
    public bool Matches(Guid? revision, long? releaseRevision) =>
        Revision == revision && (releaseRevision is null || ReleaseRevision == releaseRevision);
}

public sealed record SavedDraft(Guid Revision, DateTimeOffset UpdatedAt);

public sealed record NewDraft(Guid WorkId, string Content, int Bytes, Guid? ReleaseId, Guid Revision,
    DateTimeOffset UpdatedAt, long ReleaseRevision);

/// <summary>An immutable binary file of a project.</summary>
public sealed record DraftFile(Guid Id, long Bytes);

/// <summary>Where a file is already: in a version of the title, or, without one, among the operator's shared libraries.</summary>
public sealed record StoredFile(string Sha256, long Bytes, Guid? ReleaseId = null, string? Path = null);

public interface IDraftStore
{
    Task<DraftSnapshot?> FindAsync(Guid workId, CancellationToken ct = default);

    /// <summary>
    /// Holds the workspace's quota lock and the title until the current transaction ends. False when the title is gone.
    /// </summary>
    Task<bool> LockAsync(string workspaceId, Guid workId, CancellationToken ct = default);

    /// <summary>Whether this version of the title is still here.</summary>
    Task<bool> HasVersionAsync(Guid workId, Guid releaseId, CancellationToken ct = default);

    /// <summary>Whether the draft started from this version.</summary>
    Task<bool> StartedFromAsync(Guid workId, Guid releaseId, CancellationToken ct = default);

    /// <summary>The draft's revision and size and the title's release counter. Call it under the lock before a change.</summary>
    Task<DraftState> StateAsync(Guid workId, CancellationToken ct = default);

    Task SaveAsync(NewDraft draft, CancellationToken ct = default);

    /// <summary>
    /// Keeps these files for as long as the draft names them, and the title's others for <see cref="WorkDrafts.FileGrace"/> or
    /// <see cref="WorkDrafts.MadeGrace"/>. False when one of these isn't here.
    /// </summary>
    Task<bool> KeepFilesAsync(Guid workId, IReadOnlyCollection<string> files, DateTimeOffset now, CancellationToken ct = default);

    Task DeleteAsync(Guid workId, CancellationToken ct = default);

    Task<DraftFile?> FileAsync(Guid workId, string sha256, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>
    /// Which of these files are here already. Those that no draft names are kept until <paramref name="until"/>, or longer if they were.
    /// </summary>
    Task<IReadOnlySet<string>> RenewFilesAsync(Guid workId, IReadOnlyCollection<string> files, DateTimeOffset now, DateTimeOffset until,
        CancellationToken ct = default);

    /// <summary>Which of these files a version of the title has.</summary>
    Task<IReadOnlyList<StoredFile>> VersionFilesAsync(Guid workId, IReadOnlyCollection<string> files, CancellationToken ct = default);

    /// <summary>Files that are on their way, by their SHA-256. They count as storage at once.</summary>
    Task AddFilesAsync(Guid workId, IReadOnlyDictionary<string, DraftFile> files, DateTimeOffset until, CancellationToken ct = default);

    /// <summary>The files are stored. False when they were given up in the meantime.</summary>
    Task<bool> StoredAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

    /// <summary>Files that nobody needs from then on.</summary>
    Task ExpireFilesAsync(IReadOnlyCollection<Guid> ids, DateTimeOffset at, CancellationToken ct = default);
}

public enum DraftFileSave { Saved, TooLarge, Different }

/// <summary>Where the files of drafts are.</summary>
public interface IDraftFiles
{
    bool Enabled { get; }

    /// <summary>Streams the upload to storage and compares it with what was announced.</summary>
    Task<DraftFileSave> SaveAsync(Guid id, Stream content, long bytes, string sha256, CancellationToken ct = default);

    /// <summary>The whole file, or the part from <paramref name="start"/> to <paramref name="end"/>, both included.</summary>
    Task CopyAsync(Guid id, Stream destination, CancellationToken ct = default, long? start = null, long? end = null);

    /// <summary>The size of the operator's shared library with this digest. Null when there is none, or nobody has played with it yet.</summary>
    Task<long?> SharedAsync(string sha256, CancellationToken ct = default);

    /// <summary>Makes a file of a draft from one that is here. False when that is gone.</summary>
    Task<bool> TakeAsync(Guid id, StoredFile from, CancellationToken ct = default);

    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

public enum DraftOutcome { Ok, NotFound, Conflict, FilesMissing, Invalid, TooLarge, StorageFull, Unavailable }

public sealed record DraftResult<T>(DraftOutcome Outcome, T? Value = default)
{
    public static implicit operator DraftResult<T>(DraftOutcome outcome) => new(outcome);
}

/// <summary>Who may write a title's draft: its editors, also while the workspace can't publish or the title is hidden.</summary>
public sealed class DraftAccess(IStudioWorkStore works, IWorkspaceMemberships memberships, IDraftStore drafts, ProjectOptions projects)
{
    public async Task<IEditableWork?> OpenAsync(string workspaceId, Guid workId, string? subject, CancellationToken ct) =>
        await StudioAccess.IsEditorAsync(memberships, workspaceId, subject, ct) &&
        await works.FindAsync(workId, edit: false, ct) is { } work && work.WorkspaceId == workspaceId &&
        projects.Enabled ? work : null;

    // OpenAsync keeps strangers out of the lock queue. The title lock rechecks ownership and retirement,
    // but an editor may also have lost their role while waiting for either lock.
    public async Task<bool> LockForEditAsync(string workspaceId, Guid workId, string? subject, CancellationToken ct) =>
        await drafts.LockAsync(workspaceId, workId, ct) &&
        await StudioAccess.IsEditorAsync(memberships, workspaceId, subject, ct);
}

/// <summary><c>GET /api/workspaces/{workspaceId}/works/{workId}/draft</c>: the draft and release counter in one read.</summary>
public sealed record GetDraftQuery(string? Subject, string WorkspaceId, Guid WorkId) : IRequest<DraftSnapshot?>;

public sealed class GetDraftQueryHandler(DraftAccess access, IDraftStore drafts)
    : IRequestHandler<GetDraftQuery, DraftSnapshot?>
{
    public async Task<DraftSnapshot?> Handle(GetDraftQuery request, CancellationToken cancellationToken) =>
        await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken) is null
            ? null
            : await drafts.FindAsync(request.WorkId, cancellationToken);
}

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/works/{workId}/draft</c>: keeps what is being written.
/// <paramref name="Revision"/> is the one that the editor read or saved last, or null when there was no draft, so nobody
/// writes over somebody else's words. A project names all uploaded assets in
/// <paramref name="Files"/>, by their SHA-256.
/// </summary>
public sealed record SaveDraftCommand(string? Subject, string WorkspaceId, Guid WorkId, JsonElement Content,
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

public sealed class SaveDraftCommandHandler(DraftAccess access, IDraftStore drafts, IProjectQuota quota,
    IWorkspaceEntitlements entitlements, IUnitOfWork unitOfWork, TimeProvider clock)
    : IRequestHandler<SaveDraftCommand, DraftResult<SavedDraft>>
{
    public async Task<DraftResult<SavedDraft>> Handle(SaveDraftCommand request, CancellationToken cancellationToken)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken) is not { } title)
            return DraftOutcome.NotFound;
        var content = request.Content.GetRawText();
        var bytes = Encoding.UTF8.GetByteCount(content);
        if (bytes > WorkDrafts.MaxBytes) return DraftOutcome.TooLarge;

        await using var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken);
        if (!await access.LockForEditAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken))
            return DraftOutcome.NotFound;
        var current = await drafts.StateAsync(request.WorkId, cancellationToken);
        if (!current.Matches(request.Revision, request.ReleaseRevision)) return DraftOutcome.Conflict;
        var files = request.Files;
        if (request.ReleaseRevision is null || !WorkProject.Valid(request.Content)) return DraftOutcome.Invalid;
        // Omitting the field preserves attachments. Only an explicit empty list removes all of them.
        if (files is null && current.Revision is not null)
            files = (await drafts.FindAsync(request.WorkId, cancellationToken))?.Draft?.Files;
        if (!WorkProject.MatchesFiles(request.Content, files ?? [])) return DraftOutcome.Invalid;
        // A workspace that is full can still correct and shorten what it has.
        var growth = bytes - current.Bytes;
        if (growth > 0)
        {
            var limits = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
            if (!await quota.FitsAsync(request.WorkspaceId, growth, limits?.Limit("retained_bytes_mb"), cancellationToken))
                return DraftOutcome.StorageFull;
        }
        // The optional base version must still belong to this title.
        if (request.ReleaseId is { } version && !await drafts.HasVersionAsync(request.WorkId, version, cancellationToken))
            return DraftOutcome.FilesMissing;
        var now = clock.GetUtcNow();
        if (!await drafts.KeepFilesAsync(request.WorkId, [.. (files ?? []).Distinct()], now, cancellationToken)) return DraftOutcome.FilesMissing;
        var draft = new NewDraft(request.WorkId, content, bytes, request.ReleaseId, Guid.NewGuid(), now,
            current.ReleaseRevision);
        await drafts.SaveAsync(draft, cancellationToken);
        await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        return new(DraftOutcome.Ok, new SavedDraft(draft.Revision, now));
    }
}

/// <summary>
/// <c>DELETE /api/workspaces/{workspaceId}/works/{workId}/draft?revision=</c>: a version has it now, or its writer gave it up.
/// </summary>
public sealed record DeleteDraftCommand(string? Subject, string WorkspaceId, Guid WorkId, Guid? Revision,
    long? ReleaseRevision = null) : IRequest<DraftOutcome>;

public sealed class DeleteDraftCommandHandler(DraftAccess access, IDraftStore drafts, IUnitOfWork unitOfWork,
    TimeProvider clock) : IRequestHandler<DeleteDraftCommand, DraftOutcome>
{
    public async Task<DraftOutcome> Handle(DeleteDraftCommand request, CancellationToken cancellationToken)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken) is not { } title)
            return DraftOutcome.NotFound;
        await using var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken);
        if (!await access.LockForEditAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken))
            return DraftOutcome.NotFound;
        var current = await drafts.StateAsync(request.WorkId, cancellationToken);
        if (request.ReleaseRevision is null) return DraftOutcome.Conflict;
        if (!current.Matches(request.Revision, request.ReleaseRevision)) return DraftOutcome.Conflict;
        if (current.Revision is null) return DraftOutcome.Ok;
        var now = clock.GetUtcNow();
        await drafts.KeepFilesAsync(request.WorkId, [], now, cancellationToken);
        await drafts.DeleteAsync(request.WorkId, cancellationToken);
        await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        return DraftOutcome.Ok;
    }
}

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/works/{workId}/draft/files/{sha256}</c>: a binary asset, before
/// the draft names it. Sending one again that is still here changes nothing. An AI model made it when <paramref name="Made"/>.
/// </summary>
public sealed record SaveDraftFileCommand(string? Subject, string WorkspaceId, Guid WorkId, string Sha256,
    long? Bytes, Stream Content, bool Made = false) : IRequest<DraftOutcome>;

public sealed class SaveDraftFileCommandHandler(DraftAccess access, IDraftStore drafts, IDraftFiles files,
    IProjectQuota quota, IWorkspaceEntitlements entitlements, IUnitOfWork unitOfWork, TimeProvider clock)
    : IRequestHandler<SaveDraftFileCommand, DraftOutcome>
{
    public async Task<DraftOutcome> Handle(SaveDraftFileCommand request, CancellationToken cancellationToken)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken)
            is not { }) return DraftOutcome.NotFound;
        if (!files.Enabled) return DraftOutcome.Unavailable;
        if (request.Bytes is not > 0 || !WorkDrafts.IsSha256(request.Sha256)) return DraftOutcome.Invalid;
        if (request.Bytes > WorkDrafts.MaxFileBytes) return DraftOutcome.TooLarge;
        var file = new DraftFile(Guid.NewGuid(), request.Bytes.Value);
        await using (var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken))
        {
            if (!await access.LockForEditAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken))
                return DraftOutcome.NotFound;
            var now = clock.GetUtcNow();
            var until = now + (request.Made ? WorkDrafts.MadeGrace : WorkDrafts.FileGrace);
            var here = await drafts.RenewFilesAsync(request.WorkId, [request.Sha256], now, until, cancellationToken);
            if (here.Count > 0)
            {
                await transaction.CommitAsync(SaveConflict.None, cancellationToken);
                return DraftOutcome.Ok;
            }
            var limits = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
            if (!await quota.FitsAsync(request.WorkspaceId, file.Bytes, limits?.Limit("retained_bytes_mb"), cancellationToken))
                return DraftOutcome.StorageFull;
            await drafts.AddFilesAsync(request.WorkId, new Dictionary<string, DraftFile> { [request.Sha256] = file }, until, cancellationToken);
            await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        }
        var saved = false;
        try
        {
            var outcome = await files.SaveAsync(file.Id, request.Content, file.Bytes, request.Sha256, cancellationToken);
            saved = outcome == DraftFileSave.Saved && await drafts.StoredAsync([file.Id], CancellationToken.None);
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
            if (!saved) await drafts.ExpireFilesAsync([file.Id], clock.GetUtcNow(), CancellationToken.None);
        }
    }
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/works/{workId}/draft/files</c>: takes the files that needn't be sent, because the draft
/// or a version of the title has them, or because they are shared libraries, which everybody can have. Answers the others. That
/// another title has a file is nobody's business.
/// </summary>
public sealed record TakeDraftFilesCommand(string? Subject, string WorkspaceId, Guid WorkId, IReadOnlyList<string> Files)
    : IRequest<DraftResult<IReadOnlyList<string>>>;

public sealed class TakeDraftFilesCommandValidator : AbstractValidator<TakeDraftFilesCommand>
{
    public TakeDraftFilesCommandValidator() =>
        RuleFor(x => x.Files).Must(files => files is { Count: <= WorkDrafts.MaxFiles } && files.All(WorkDrafts.IsSha256))
            .WithMessage($"Name up to {WorkDrafts.MaxFiles} files by their SHA-256.");
}

public sealed class TakeDraftFilesCommandHandler(DraftAccess access, IDraftStore drafts, IDraftFiles files,
    IProjectQuota quota, IWorkspaceEntitlements entitlements, IUnitOfWork unitOfWork, TimeProvider clock)
    : IRequestHandler<TakeDraftFilesCommand, DraftResult<IReadOnlyList<string>>>
{
    public async Task<DraftResult<IReadOnlyList<string>>> Handle(TakeDraftFilesCommand request, CancellationToken cancellationToken)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken)
            is not { }) return DraftOutcome.NotFound;
        if (!files.Enabled) return DraftOutcome.Unavailable;
        var missing = request.Files.ToHashSet(StringComparer.Ordinal);
        var known = new List<StoredFile>();
        foreach (var sha256 in missing)
            if (await files.SharedAsync(sha256, cancellationToken) is { } bytes) known.Add(new(sha256, bytes));
        Dictionary<string, (DraftFile File, StoredFile From)> taking;
        await using (var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken))
        {
            if (!await access.LockForEditAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken))
                return DraftOutcome.NotFound;
            var now = clock.GetUtcNow();
            missing.ExceptWith(await drafts.RenewFilesAsync(request.WorkId, missing, now, now + WorkDrafts.FileGrace, cancellationToken));
            known.AddRange(await drafts.VersionFilesAsync(request.WorkId, missing, cancellationToken));
            taking = known.Where(from => missing.Contains(from.Sha256) && from.Bytes <= WorkDrafts.MaxFileBytes)
                .DistinctBy(from => from.Sha256)
                .ToDictionary(from => from.Sha256, from => (new DraftFile(Guid.NewGuid(), from.Bytes), from), StringComparer.Ordinal);
            if (taking.Count > 0)
            {
                var limits = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
                if (!await quota.FitsAsync(request.WorkspaceId, taking.Values.Sum(one => one.File.Bytes),
                        limits?.Limit("retained_bytes_mb"), cancellationToken)) return DraftOutcome.StorageFull;
                await drafts.AddFilesAsync(request.WorkId, taking.ToDictionary(one => one.Key, one => one.Value.File),
                    now + WorkDrafts.FileGrace, cancellationToken);
            }
            await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        }
        if (taking.Count == 0) return new(DraftOutcome.Ok, [.. missing]);
        var taken = new ConcurrentDictionary<string, Guid>(StringComparer.Ordinal);
        var saved = false;
        try
        {
            await Parallel.ForEachAsync(taking, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
                async (one, token) =>
                {
                    if (await files.TakeAsync(one.Value.File.Id, one.Value.From, token)) taken[one.Key] = one.Value.File.Id;
                });
            saved = await drafts.StoredAsync([.. taken.Values], CancellationToken.None);
        }
        finally
        {
            // What wasn't copied is removed with its row.
            if (!saved) taken.Clear();
            await drafts.ExpireFilesAsync([.. taking.Where(one => !taken.ContainsKey(one.Key)).Select(one => one.Value.File.Id)],
                clock.GetUtcNow(), CancellationToken.None);
        }
        if (!saved) return DraftOutcome.NotFound;
        missing.ExceptWith(taken.Keys);
        return new(DraftOutcome.Ok, [.. missing]);
    }
}

/// <summary><c>GET /api/workspaces/{workspaceId}/works/{workId}/draft/files/{sha256}</c>, for the title's editors.</summary>
public sealed record ReadDraftFileQuery(string? Subject, string WorkspaceId, Guid WorkId, string Sha256)
    : IRequest<DraftFile?>;

public sealed class ReadDraftFileQueryHandler(DraftAccess access, IDraftStore drafts, IDraftFiles files, TimeProvider clock)
    : IRequestHandler<ReadDraftFileQuery, DraftFile?>
{
    public async Task<DraftFile?> Handle(ReadDraftFileQuery request, CancellationToken cancellationToken) =>
        files.Enabled &&
        await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken) is not null
            ? await drafts.FileAsync(request.WorkId, request.Sha256, clock.GetUtcNow(), cancellationToken) : null;
}
