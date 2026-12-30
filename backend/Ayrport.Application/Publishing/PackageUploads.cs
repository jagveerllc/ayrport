using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Publishing;

/// <summary><see cref="Busy"/>: too many ZIPs are being joined from parts; the same request works in a moment.</summary>
public enum PackageStoreOutcome { Stored, TooLarge, Empty, InvalidParts, Conflict, Busy }

/// <summary>What storing an upload's body kept: its size, SHA-256 and where the processor finds it.</summary>
public sealed record StoredPackage(PackageStoreOutcome Outcome, long Bytes = 0, string Sha256 = "",
    string ArchivePath = "");

/// <summary>
/// Where uploaded packages go before the processor checks them: the local filesystem (with the local processor, in
/// Development) or the private upload bucket (with processor Jobs). The API never unpacks them.
/// </summary>
public interface IPackageUploadStorage : IPackagePartStorage
{
    /// <summary>Storage and processing can take packages in this deployment.</summary>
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

/// <summary>An upload as the studio polls it; <see cref="Status"/> is Pending, Processing, Ready or Failed.</summary>
public sealed record UploadView(Guid Id, Guid GameId, string Status, long ArchiveBytes, Guid? ReleaseId,
    string? ErrorCode)
{
    /// <summary>Why it failed and what to change, for the publisher.</summary>
    public string? Detail => ErrorCode is null ? null : PackageRejections.Explain(ErrorCode);
}

/// <summary>A stored package's upload row; its release takes <see cref="Version"/> (<see cref="ReleaseDetails"/>).</summary>
public sealed record NewUpload(Guid Id, Guid GameId, string WorkspaceId, string CreatedBySubject, long ArchiveBytes,
    string ArchiveSha256, string ArchivePath, DateTimeOffset CreatedAt, string? Version = null, int? ReleaseSchema = null);

public interface IGameUploadStore
{
    /// <summary>Adds a Pending upload, written by <see cref="IUnitOfWork.SaveAsync"/>.</summary>
    void Add(NewUpload upload);

    /// <summary>The upload when it is the game's, in that workspace.</summary>
    Task<UploadView?> GetAsync(Guid uploadId, Guid gameId, string workspaceId, CancellationToken ct = default);
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/games/{gameId}/uploads</c>: an editor of a workspace that may publish
/// uploads a ZIP package for the processor. A title that a moderator hid takes no new packages. The body is checked only after
/// access, so nobody learns about a game they can't edit: its declared length against the workspace's
/// <c>upload_bytes_mb</c> (at most 256 MiB), its type, then its actual length as it streams into storage.
/// <see cref="Version"/> (the <c>version</c> query parameter) becomes the release's version label.
/// </summary>
public sealed record UploadPackageCommand(string? Subject, string WorkspaceId, Guid GameId, long? ContentLength,
    string? ContentType, Stream Body, string? Version = null, UploadParts? Parts = null, ProjectRevision? Project = null,
    int? ReleaseSchema = null)
    : IRequest<StudioResult<UploadView>>;

public sealed class UploadPackageCommandValidator : AbstractValidator<UploadPackageCommand>
{
    public UploadPackageCommandValidator()
    {
        RuleFor(x => x.Version).Must(ReleaseDetails.IsValidVersion)
            .WithMessage(UpdateReleaseDetailsCommandValidator.InvalidVersion);
        RuleFor(x => x.ReleaseSchema).Equal(GamePackageManifest.ArtifactSchemaVersion)
            .WithMessage("Only release schema 3 is supported for multimedia artifacts.");
        RuleFor(x => x.Parts).Must(p => p is null || p.Valid)
            .WithMessage("Supply ordered, distinct part IDs and the ZIP's lowercase SHA-256.");
    }
}

public sealed class UploadPackageCommandHandler(
    IPackageUploadStorage storage, IStudioGameStore store, IGameUploadStore uploads,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, IUnitOfWork unitOfWork,
    TimeProvider clock, StoryOptions? stories = null, IProjectSources? sources = null) : IRequestHandler<UploadPackageCommand, StudioResult<UploadView>>,
    IRequestHandler<StoreUploadPartCommand, StudioResult<UploadPartView>>
{
    private async Task<StudioResult<long>> LimitAsync(string? subject, string workspaceId, Guid gameId,
        CancellationToken ct, bool project = false)
    {
        if (!storage.CanUpload)
            return StudioOutcome.UploadsUnavailable;
        var game = await store.FindAsync(gameId, edit: false, ct);
        if (game is null || game.WorkspaceId != workspaceId || game.RemixCredit is not null && !project ||
            PublicationKinds.IsNative(game.Kind) || game.Kind == PublicationKinds.Story && stories?.Uploads != true)
            return StudioOutcome.NotFound;
        var membership = await memberships.GetAsync(workspaceId, subject!, ct);
        var entitlement = await entitlements.GetAsync(workspaceId, ct);
        var decision = GameAccess.CanPublish(workspaceId, subject, membership, entitlement, clock.GetUtcNow());
        if (decision != AccessDecision.Allowed)
            return StudioAccess.Refusal(decision);
        if (game.IsHidden)
            return StudioOutcome.Hidden;
        return StudioResult<long>.Ok(Math.Min(GamePackageInspector.MaxArchiveBytes,
            (long)(entitlement?.Limit("upload_bytes_mb") ?? 256) * 1024 * 1024));
    }

    public async Task<StudioResult<UploadPartView>> Handle(StoreUploadPartCommand request, CancellationToken ct)
    {
        var access = await LimitAsync(request.Subject, request.WorkspaceId, request.GameId, ct);
        if (access.Outcome != StudioOutcome.Ok) return access.Outcome;
        var max = Math.Min(access.Value, UploadParts.MaxBytes);
        if (request.ContentLength > max) return StudioOutcome.PackageTooLarge;
        if (!string.Equals(request.ContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return StudioOutcome.PartTypeRequired;
        var id = Guid.CreateVersion7(clock.GetUtcNow());
        var key = UploadParts.Key(request.Subject, request.WorkspaceId, request.GameId, id);
        var stored = await storage.StorePartAsync(key, request.Body, max, ct);
        if (stored.Outcome == PackageStoreOutcome.TooLarge) return StudioOutcome.PackageTooLarge;
        if (stored.Outcome == PackageStoreOutcome.Empty) return StudioOutcome.EmptyPackage;
        return StudioResult<UploadPartView>.Ok(new UploadPartView(id, stored.Bytes, stored.Sha256));
    }

    public async Task<StudioResult<UploadView>> Handle(UploadPackageCommand request,
        CancellationToken cancellationToken)
    {
        var access = await LimitAsync(request.Subject, request.WorkspaceId, request.GameId, cancellationToken, request.Project is not null);
        if (access.Outcome != StudioOutcome.Ok) return access.Outcome;
        var max = access.Value;
        if (request.ContentLength is > 0 && request.ContentLength > max)
            return StudioOutcome.PackageTooLarge;
        if (!string.Equals(request.ContentType, "application/zip", StringComparison.OrdinalIgnoreCase))
            return StudioOutcome.ZipRequired;

        if (request.Project is { } project)
            return sources is null || request.Parts is not null ? StudioOutcome.NotFound :
                await sources.UploadAsync(request, project, max, cancellationToken);

        Guid id;
        StoredPackage stored;
        Guid[]? keys = null;
        if (request.Parts is { } parts)
        {
            keys = parts.PartIds!.Select(part =>
                UploadParts.Key(request.Subject, request.WorkspaceId, request.GameId, part)).ToArray();
            id = parts.UploadId(keys, ReleaseDetails.Version(request.Version), request.ReleaseSchema);
            var existing = await uploads.GetAsync(id, request.GameId, request.WorkspaceId, cancellationToken);
            if (existing != null) return StudioResult<UploadView>.Ok(existing);
            var now = clock.GetUtcNow();
            if (!parts.PartIds!.All(part => UploadParts.Current(part, now))) return StudioOutcome.InvalidUploadParts;
            stored = await storage.AssembleAsync(id, keys, parts.Sha256!, max, cancellationToken);
            if (stored.Outcome == PackageStoreOutcome.Busy) return StudioOutcome.UploadsBusy;
            if (stored.Outcome is PackageStoreOutcome.InvalidParts or PackageStoreOutcome.Conflict)
            {
                // A concurrent completion may already have committed and removed the parts.
                existing = await uploads.GetAsync(id, request.GameId, request.WorkspaceId, cancellationToken);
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
            uploads.Add(new NewUpload(id, request.GameId, request.WorkspaceId, request.Subject!, stored.Bytes, stored.Sha256,
                stored.ArchivePath, clock.GetUtcNow(), ReleaseDetails.Version(request.Version), request.ReleaseSchema));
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
        return StudioResult<UploadView>.Ok(new UploadView(id, request.GameId, "Pending", stored.Bytes, null, null));
    }
}

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/games/{gameId}/uploads/{uploadId}</c>: an upload's processing state, for the
/// workspace's editors.
/// </summary>
public sealed record GetUploadQuery(string? Subject, string WorkspaceId, Guid GameId, Guid UploadId)
    : IRequest<UploadView?>;

public sealed class GetUploadQueryHandler(
    IStudioGameStore store, IGameUploadStore uploads, IWorkspaceMemberships memberships)
    : IRequestHandler<GetUploadQuery, UploadView?>
{
    public async Task<UploadView?> Handle(GetUploadQuery request, CancellationToken cancellationToken)
    {
        var game = await store.FindAsync(request.GameId, edit: false, cancellationToken);
        if (game is null || game.WorkspaceId != request.WorkspaceId ||
            await memberships.GetAsync(game.WorkspaceId, request.Subject!, cancellationToken) is not
                { Role: not WorkspaceRole.Viewer })
            return null;
        return await uploads.GetAsync(request.UploadId, request.GameId, request.WorkspaceId, cancellationToken);
    }
}
