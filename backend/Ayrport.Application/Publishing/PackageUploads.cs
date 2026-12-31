using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Format;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Publishing;

/// <summary><see cref="Busy"/>: too many files are being joined from parts; the same request works in a moment.</summary>
public enum PackageStoreOutcome { Stored, TooLarge, Empty, InvalidParts, Conflict, Busy }

/// <summary>What storing an upload's body kept: its size, SHA-256 and where the processor finds it.</summary>
public sealed record StoredPackage(PackageStoreOutcome Outcome, long Bytes = 0, string Sha256 = "",
    string ArchivePath = "");

/// <summary>
/// Where uploaded files go before the processor checks them: the local filesystem (with the local processor, in
/// Development) or the private upload bucket (with processor Jobs). The API never unpacks them.
/// </summary>
public interface IPackageUploadStorage : IPackagePartStorage
{
    /// <summary>Storage and processing can take files in this deployment.</summary>
    bool CanUpload { get; }

    /// <summary>
    /// Streams <paramref name="body"/> into storage. Nothing is kept when it has more than <paramref name="maxBytes"/>
    /// (<see cref="PackageStoreOutcome.TooLarge"/>) or no bytes (<see cref="PackageStoreOutcome.Empty"/>), or when
    /// storing fails (which throws).
    /// </summary>
    Task<StoredPackage> StoreAsync(Guid uploadId, Stream body, long maxBytes, CancellationToken ct = default);

    /// <summary>Removes what <see cref="StoreAsync"/> kept, when the upload couldn't be recorded. Best effort.</summary>
    Task DiscardAsync(Guid uploadId, CancellationToken ct = default);
}

/// <summary>
/// An upload as its workspace polls it; <see cref="Status"/> is Pending, Processing, Ready or Failed. A ready one names the
/// title and the version that it became, or that was there already.
/// </summary>
/// <param name="ErrorPlace">What in the file the error is about.</param>
/// <param name="ErrorRule">The rule of the format that it breaks.</param>
public sealed record UploadView(Guid Id, string Status, long Bytes, Guid? WorkId = null, Guid? ReleaseId = null, string? Version = null,
    string? Fingerprint = null, string? ErrorCode = null, string? ErrorPlace = null, string? ErrorRule = null)
{
    /// <summary>Why it failed and what to change, for the maker.</summary>
    public string? Detail => ErrorCode is null ? null : PackageRejections.Explain(ErrorCode, ErrorPlace, ErrorRule);
}

/// <summary>A stored file's upload row.</summary>
/// <param name="WorkId">The title that it has to be a version of; null when the file's <c>id</c> decides.</param>
/// <param name="DraftRevision">The title's draft that Studio packed.</param>
public sealed record NewUpload(Guid Id, Guid? WorkId, string WorkspaceId, string CreatedBySubject, long ArchiveBytes,
    string ArchiveSha256, string ArchivePath, DateTimeOffset CreatedAt, Guid? DraftRevision = null);

public interface IWorkUploadStore
{
    /// <summary>Adds a Pending upload, written by <see cref="IUnitOfWork.SaveAsync"/>.</summary>
    void Add(NewUpload upload);

    /// <summary>The upload when it is one of that workspace.</summary>
    Task<UploadView?> GetAsync(Guid uploadId, string workspaceId, CancellationToken ct = default);
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/uploads</c>: an editor of a workspace that may publish uploads an <c>.ayr</c> file for
/// the isolated check. It becomes a version of the title with the file's <c>id</c>, or a new private title. The body is
/// checked only after access, so nobody learns about a work they can't edit: its declared length against the workspace's
/// <c>upload_bytes_mb</c> (at most 256 MiB), its type, then its actual length as it streams into storage.
/// </summary>
/// <param name="WorkId">The title that the file has to be a version of.</param>
/// <param name="Draft">The revision of the title's draft that was packed, for a version made in Studio. When nobody has saved
/// another one by the end of the check, the draft follows its version.</param>
public sealed record UploadPackageCommand(string? Subject, string WorkspaceId, Guid? WorkId, long? ContentLength,
    string? ContentType, Stream Body, UploadParts? Parts = null, Guid? Draft = null)
    : IRequest<StudioResult<UploadView>>;

public sealed class UploadPackageCommandValidator : AbstractValidator<UploadPackageCommand>
{
    public UploadPackageCommandValidator()
    {
        RuleFor(x => x.Parts).Must(p => p is null || p.Valid)
            .WithMessage("Supply ordered, distinct part IDs and the file's lowercase SHA-256.");
        RuleFor(x => x.Draft).Must((command, draft) => draft is null || command.WorkId is not null)
            .WithMessage("Name the title whose draft this is.");
    }
}

/// <summary>Who may send a file to a workspace, and how large it may be.</summary>
public sealed class UploadAccess(IPackageUploadStorage storage, IStudioWorkStore store, IDraftStore drafts,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, TimeProvider clock)
{
    /// <param name="draft">The draft that was packed. A remix takes nothing else, so no key or assistant replaces what its people made.</param>
    public async Task<StudioResult<long>> LimitAsync(string? subject, string workspaceId, Guid? workId, CancellationToken ct,
        Guid? draft = null)
    {
        if (!storage.CanUpload)
            return StudioOutcome.UploadsUnavailable;
        var hidden = false;
        if (workId is { } id)
        {
            var work = await store.FindAsync(id, edit: false, ct);
            if (work is null || work.WorkspaceId != workspaceId || work.RemixCredit is not null && draft is null)
                return StudioOutcome.NotFound;
            hidden = work.IsHidden;
        }
        var membership = await memberships.GetAsync(workspaceId, subject!, ct);
        var entitlement = await entitlements.GetAsync(workspaceId, ct);
        var decision = WorkAccess.CanPublish(workspaceId, subject, membership, entitlement, clock.GetUtcNow());
        if (decision != AccessDecision.Allowed)
            return StudioAccess.Refusal(decision);
        if (hidden)
            return StudioOutcome.Hidden;
        if (draft is not null && await drafts.StateAsync(workId!.Value, ct) is var state &&
            (state.Revision != draft || state.SavedAgainst != state.ReleaseRevision))
            return StudioOutcome.DraftConflict;
        return StudioResult<long>.Ok(Math.Min(new AyrLimits().File,
            (long)(entitlement?.Limit("upload_bytes_mb") ?? 256) * 1024 * 1024));
    }
}

public sealed class UploadPackageCommandHandler(IPackageUploadStorage storage, IWorkUploadStore uploads, UploadAccess rights,
    IUnitOfWork unitOfWork, TimeProvider clock) : IRequestHandler<UploadPackageCommand, StudioResult<UploadView>>,
    IRequestHandler<StoreUploadPartCommand, StudioResult<UploadPartView>>
{
    public async Task<StudioResult<UploadPartView>> Handle(StoreUploadPartCommand request, CancellationToken ct)
    {
        var access = await rights.LimitAsync(request.Subject, request.WorkspaceId, workId: null, ct);
        if (access.Outcome != StudioOutcome.Ok) return access.Outcome;
        var max = Math.Min(access.Value, UploadParts.MaxBytes);
        if (request.ContentLength > max) return StudioOutcome.PackageTooLarge;
        if (!string.Equals(request.ContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return StudioOutcome.PartTypeRequired;
        var id = Guid.CreateVersion7(clock.GetUtcNow());
        var stored = await storage.StorePartAsync(UploadParts.Key(request.Subject, request.WorkspaceId, id), request.Body, max, ct);
        if (stored.Outcome == PackageStoreOutcome.TooLarge) return StudioOutcome.PackageTooLarge;
        if (stored.Outcome == PackageStoreOutcome.Empty) return StudioOutcome.EmptyPackage;
        return StudioResult<UploadPartView>.Ok(new UploadPartView(id, stored.Bytes, stored.Sha256));
    }

    public async Task<StudioResult<UploadView>> Handle(UploadPackageCommand request,
        CancellationToken cancellationToken)
    {
        var access = await rights.LimitAsync(request.Subject, request.WorkspaceId, request.WorkId, cancellationToken, request.Draft);
        if (access.Outcome != StudioOutcome.Ok) return access.Outcome;
        var max = access.Value;
        if (request.ContentLength is > 0 && request.ContentLength > max)
            return StudioOutcome.PackageTooLarge;
        if (request.Parts is null && !string.Equals(request.ContentType?.Split(';')[0].Trim(), AyrFile.MediaType, StringComparison.OrdinalIgnoreCase))
            return StudioOutcome.PackageTypeRequired;

        Guid id;
        StoredPackage stored;
        Guid[]? keys = null;
        if (request.Parts is { } parts)
        {
            keys = [.. parts.PartIds!.Select(part => UploadParts.Key(request.Subject, request.WorkspaceId, part))];
            id = parts.UploadId(keys, request.WorkId, request.Draft);
            var existing = await uploads.GetAsync(id, request.WorkspaceId, cancellationToken);
            if (existing != null) return StudioResult<UploadView>.Ok(existing);
            var now = clock.GetUtcNow();
            if (!parts.PartIds!.All(part => UploadParts.Current(part, now))) return StudioOutcome.InvalidUploadParts;
            stored = await storage.AssembleAsync(id, keys, parts.Sha256!, max, cancellationToken);
            if (stored.Outcome == PackageStoreOutcome.Busy) return StudioOutcome.UploadsBusy;
            if (stored.Outcome is PackageStoreOutcome.InvalidParts or PackageStoreOutcome.Conflict)
            {
                // A concurrent completion may already have committed and removed the parts.
                existing = await uploads.GetAsync(id, request.WorkspaceId, cancellationToken);
                if (existing != null) return StudioResult<UploadView>.Ok(existing);
                return stored.Outcome == PackageStoreOutcome.Conflict
                    ? StudioOutcome.UploadInProgress : StudioOutcome.InvalidUploadParts;
            }
        }
        else
        {
            id = Guid.NewGuid();
            stored = await storage.StoreAsync(id, request.Body, max, cancellationToken);
        }
        if (stored.Outcome == PackageStoreOutcome.TooLarge)
            return StudioOutcome.PackageTooLarge;
        if (stored.Outcome == PackageStoreOutcome.Empty)
            return StudioOutcome.EmptyPackage;
        try
        {
            uploads.Add(new NewUpload(id, request.WorkId, request.WorkspaceId, request.Subject!, stored.Bytes, stored.Sha256,
                stored.ArchivePath, clock.GetUtcNow(), request.Draft));
            await unitOfWork.SaveAsync(SaveConflict.None, cancellationToken);
        }
        catch
        {
            // No upload row will ever name what was stored, so nothing else would remove it.
            await storage.DiscardAsync(id, CancellationToken.None);
            throw;
        }
        if (keys is not null)
            await storage.DiscardPartsAsync(keys);
        return StudioResult<UploadView>.Ok(new UploadView(id, "Pending", stored.Bytes, request.WorkId));
    }
}

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/uploads/{uploadId}</c>: how far the check of a file is, for the workspace's editors.
/// </summary>
public sealed record GetUploadQuery(string? Subject, string WorkspaceId, Guid UploadId) : IRequest<UploadView?>;

public sealed class GetUploadQueryHandler(IWorkUploadStore uploads, IWorkspaceMemberships memberships)
    : IRequestHandler<GetUploadQuery, UploadView?>
{
    public async Task<UploadView?> Handle(GetUploadQuery request, CancellationToken cancellationToken) =>
        await StudioAccess.IsEditorAsync(memberships, request.WorkspaceId, request.Subject, cancellationToken)
            ? await uploads.GetAsync(request.UploadId, request.WorkspaceId, cancellationToken) : null;
}
