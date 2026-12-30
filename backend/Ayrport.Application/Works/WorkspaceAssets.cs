using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.Works;

public sealed record AssetTitleUse(Guid GameId, string Title, Guid MediaId, bool Draft, Guid[] ReleaseIds, bool Live,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DraftRevision = null);

/// <summary>Ids in Dependencies and UsedBy always identify immutable versions, never a moving asset head.</summary>
public sealed record AssetVersion(Guid Id, Guid AssetId, int Version, string Name, string Rights, string[] Tags,
    string Kind, string ContentType, long Bytes, string Sha256, DateTimeOffset CreatedAt, Guid[] Dependencies, Guid[] UsedBy,
    AssetTitleUse[] TitleUses);

public sealed record AssetUpload(string Name, string Rights, string Kind, string ContentType, long Bytes, string Sha256,
    string[]? Tags = null, Guid[]? Dependencies = null, Guid? PreviousId = null);
public sealed record AssetReservation(Guid Id);
public sealed record AssetObject(Guid BlobId, long Bytes, string Sha256, string ContentType, bool Stored);

public enum AssetOutcome { Ok, NotFound, Invalid, TooLarge, StorageFull, Unavailable, Conflict, InUse, Full }
public sealed record AssetResult<T>(AssetOutcome Outcome, T? Value = default)
{
    public static implicit operator AssetResult<T>(AssetOutcome outcome) => new(outcome);
}

public interface IWorkspaceAssetStore
{
    Task<bool> StorySourcesAvailableAsync(string workspaceId, JsonElement content, IReadOnlyList<string> files, CancellationToken ct);
    Task<AssetVersion[]> ListAsync(string workspaceId, CancellationToken ct);
    Task<AssetObject?> FindAsync(string workspaceId, Guid id, DateTimeOffset? pendingAt, CancellationToken ct);
    Task LockAsync(string workspaceId, CancellationToken ct);
    Task<AssetResult<AssetReservation>> ReserveAsync(string workspaceId, AssetUpload upload, int? limitMb,
        DateTimeOffset now, CancellationToken ct);
    Task<AssetResult<AssetVersion>> CompleteAsync(string workspaceId, Guid id, DateTimeOffset now, CancellationToken ct);
    Task AbandonAsync(string workspaceId, Guid id, CancellationToken ct);
    Task<AssetOutcome> DeleteAsync(string workspaceId, Guid assetId, Guid revision, CancellationToken ct);
}

public sealed record ListWorkspaceAssets(string? Subject, string WorkspaceId) : IRequest<AssetVersion[]?>;
public sealed record ReadWorkspaceAsset(string? Subject, string WorkspaceId, Guid Id) : IRequest<AssetObject?>;
public sealed record ReserveWorkspaceAsset(string? Subject, string WorkspaceId, AssetUpload Upload)
    : IRequest<AssetResult<AssetReservation>>;
public sealed record StoreWorkspaceAsset(string? Subject, string WorkspaceId, Guid Id, long? Bytes, Stream Content)
    : IRequest<AssetResult<AssetVersion>>;
public sealed record DeleteWorkspaceAsset(string? Subject, string WorkspaceId, Guid AssetId, Guid Revision)
    : IRequest<AssetOutcome>;

/// <summary>Workspace sources have no publication or delivery route. A title imports an independent, checked copy.</summary>
public sealed class WorkspaceAssetHandler(IWorkspaceAssetStore store, IDraftFiles files, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IUnitOfWork unit, TimeProvider clock) :
    IRequestHandler<ListWorkspaceAssets, AssetVersion[]?>,
    IRequestHandler<ReadWorkspaceAsset, AssetObject?>,
    IRequestHandler<ReserveWorkspaceAsset, AssetResult<AssetReservation>>,
    IRequestHandler<StoreWorkspaceAsset, AssetResult<AssetVersion>>,
    IRequestHandler<DeleteWorkspaceAsset, AssetOutcome>
{
    private Task<bool> Editor(string workspaceId, string? subject, CancellationToken ct) =>
        StudioAccess.IsEditorAsync(memberships, workspaceId, subject, ct);

    public async Task<AssetVersion[]?> Handle(ListWorkspaceAssets request, CancellationToken ct) =>
        await Editor(request.WorkspaceId, request.Subject, ct) ? await store.ListAsync(request.WorkspaceId, ct) : null;

    public async Task<AssetObject?> Handle(ReadWorkspaceAsset request, CancellationToken ct) =>
        files.Enabled && await Editor(request.WorkspaceId, request.Subject, ct)
            ? await store.FindAsync(request.WorkspaceId, request.Id, pendingAt: null, ct) : null;

    public async Task<AssetResult<AssetReservation>> Handle(ReserveWorkspaceAsset request, CancellationToken ct)
    {
        var workspace = request.WorkspaceId;
        if (!await Editor(workspace, request.Subject, ct)) return AssetOutcome.NotFound;
        if (!files.Enabled) return AssetOutcome.Unavailable;
        var check = AssetFormats.Check(request.Upload);
        if (check != AssetOutcome.Ok) return check;
        await using var tx = await unit.BeginAsync(IsolationLevel.ReadCommitted, ct);
        await store.LockAsync(workspace, ct);
        if (!await Editor(workspace, request.Subject, ct)) return AssetOutcome.NotFound;
        var limits = await entitlements.GetAsync(workspace, ct);
        var result = await store.ReserveAsync(workspace, request.Upload, limits?.Limit("retained_bytes_mb"),
            clock.GetUtcNow(), ct);
        if (result.Outcome == AssetOutcome.Ok) await tx.CommitAsync(SaveConflict.None, ct);
        return result;
    }

    public async Task<AssetResult<AssetVersion>> Handle(StoreWorkspaceAsset request, CancellationToken ct)
    {
        var workspace = request.WorkspaceId;
        if (!await Editor(workspace, request.Subject, ct)) return AssetOutcome.NotFound;
        if (!files.Enabled) return AssetOutcome.Unavailable;
        var upload = await store.FindAsync(workspace, request.Id, clock.GetUtcNow(), ct);
        if (upload == null) return AssetOutcome.NotFound;

        var completed = false;
        try
        {
            // Do not hold the workspace lock while waiting on the client's connection.
            if (request.Bytes != upload.Bytes) return AssetOutcome.Invalid;
            var data = new byte[upload.Bytes];
            await request.Content.ReadExactlyAsync(data, ct);
            if (Convert.ToHexStringLower(SHA256.HashData(data)) != upload.Sha256 ||
                !AssetFormats.Matches(upload.ContentType, data)) return AssetOutcome.Invalid;

            await using var tx = await unit.BeginAsync(IsolationLevel.ReadCommitted, ct);
            await store.LockAsync(workspace, ct);
            if (!await Editor(workspace, request.Subject, ct)) return AssetOutcome.NotFound;
            // A simultaneous upload may already have supplied this digest, or the reservation may be gone.
            var current = await store.FindAsync(workspace, request.Id, clock.GetUtcNow(), ct);
            if (current == null) return AssetOutcome.NotFound;
            if (!current.Stored)
            {
                using var stream = new MemoryStream(data, writable: false);
                if (await files.SaveAsync(current.BlobId, stream, current.Bytes, current.Sha256, ct) != DraftFileSave.Saved)
                    return AssetOutcome.Unavailable;
                if (!await Editor(workspace, request.Subject, ct)) return AssetOutcome.NotFound;
            }
            var result = await store.CompleteAsync(workspace, request.Id, clock.GetUtcNow(), ct);
            if (result.Outcome != AssetOutcome.Ok) return result;
            await tx.CommitAsync(SaveConflict.None, ct);
            completed = true;
            return result;
        }
        catch (EndOfStreamException) { return AssetOutcome.Invalid; }
        finally
        {
            // Only removes a still-pending version. The object counts until durable cleanup succeeds.
            if (!completed) await store.AbandonAsync(workspace, request.Id, CancellationToken.None);
        }
    }

    public async Task<AssetOutcome> Handle(DeleteWorkspaceAsset request, CancellationToken ct)
    {
        if (!await Editor(request.WorkspaceId, request.Subject, ct)) return AssetOutcome.NotFound;
        await using var tx = await unit.BeginAsync(IsolationLevel.ReadCommitted, ct);
        await store.LockAsync(request.WorkspaceId, ct);
        if (!await Editor(request.WorkspaceId, request.Subject, ct)) return AssetOutcome.NotFound;
        var result = await store.DeleteAsync(request.WorkspaceId, request.AssetId, request.Revision, ct);
        if (result == AssetOutcome.Ok) await tx.CommitAsync(SaveConflict.None, ct);
        return result;
    }
}
