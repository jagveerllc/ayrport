using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Application.Delivery;

/// <summary>Who asked to keep a version, and what they get: the file for everyone, or for editors with its source part.</summary>
/// <param name="ApprovedNotice">The content notice that they agreed to, as with a launch.</param>
public sealed record DownloadRow(Guid WorkId, Guid ReleaseId, string? Subject, bool ForEditors, string? ApprovedNotice = null);

public interface IDownloadStore
{
    /// <summary>Adds the download, written by <see cref="IUnitOfWork.SaveAsync"/>.</summary>
    void Add(DownloadRow download, string tokenHash, DateTimeOffset expiresAt);

    Task<DownloadRow?> FindAsync(string tokenHash, DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>
/// The address of a download needs no sign-in, because a browser that saves a file sends none. So its token is all that it takes: 256
/// random bits, of which only the hash is stored, good for one file and ten minutes.
/// </summary>
public static class DownloadTokens
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
}

/// <param name="Name">What the browser calls the file.</param>
public sealed record PreparedDownload(string Token, string Name, long Bytes, DateTimeOffset ExpiresAt);

/// <summary>
/// <c>POST /api/works/{workId}/downloads</c>: the active version as a file to keep, for who may play the work, when its maker allows
/// that and it isn't for sale. It has no source part.
/// </summary>
public sealed record PrepareDownloadCommand(string? Subject, Guid WorkId) : IRequest<DeliveryResult<PreparedDownload>>;

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/works/{workId}/releases/{releaseId}/downloads</c>: any version for the title's editors, as it was
/// uploaded. They need no publishing right, and get it also while a moderator hides the title: it is their work. A remix has none.
/// </summary>
public sealed record PrepareReleaseDownloadCommand(string? Subject, string WorkspaceId, Guid WorkId, Guid ReleaseId)
    : IRequest<DeliveryResult<PreparedDownload>>;

/// <summary><c>GET /api/downloads/{token}</c>: asked for every part of the file, so it ends with the right to the work.</summary>
public sealed record OpenDownloadQuery(string? Token) : IRequest<DeliveryResult<DownloadGrant>>;

/// <summary>A packed file that may be sent now (<see cref="ReleasePackages"/>).</summary>
public sealed record DownloadGrant(Guid ReleaseId, string Path, string Name, long Bytes, string WorkspaceId, int? DeliveryLimitMb,
    string? Subject) : IMeteredFile;

public sealed class DownloadsHandler(IWorkDeliveryConfig delivery, WorkReadService access, IWorkRepository versions,
    IStudioWorkStore works, IWorkReleaseStore releases, IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements,
    IDownloadStore downloads, IDeliveryMeter meter, IUnitOfWork unitOfWork, TimeProvider clock)
    : IRequestHandler<PrepareDownloadCommand, DeliveryResult<PreparedDownload>>,
      IRequestHandler<PrepareReleaseDownloadCommand, DeliveryResult<PreparedDownload>>,
      IRequestHandler<OpenDownloadQuery, DeliveryResult<DownloadGrant>>
{
    public async Task<DeliveryResult<PreparedDownload>> Handle(PrepareDownloadCommand request, CancellationToken cancellationToken)
    {
        var read = await access.ReadToPlayAsync(request.WorkId, request.Subject, cancellationToken: cancellationToken);
        if (read.Decision == AccessDecision.DownloadLimit) return DeliveryOutcome.DownloadLimit;
        if (!access.MayDownload(read) || await versions.GetActiveAsync(request.WorkId, cancellationToken) is not { } active)
            return DeliveryOutcome.NotFound;
        return await PrepareAsync(new(request.WorkId, active.Id, request.Subject, ForEditors: false, read.Work!.Content.NoticeVersion()),
            cancellationToken);
    }

    public async Task<DeliveryResult<PreparedDownload>> Handle(PrepareReleaseDownloadCommand request, CancellationToken cancellationToken) =>
        await works.FindAsync(request.WorkId, edit: false, cancellationToken) is { } work && work.WorkspaceId == request.WorkspaceId
            ? await PrepareAsync(new(request.WorkId, request.ReleaseId, request.Subject, ForEditors: true), cancellationToken)
            : DeliveryOutcome.NotFound;

    public async Task<DeliveryResult<DownloadGrant>> Handle(OpenDownloadQuery request, CancellationToken cancellationToken) =>
        LaunchTokens.IsWellFormed(request.Token) &&
        await downloads.FindAsync(SecretTokens.Hash(request.Token!), clock.GetUtcNow(), cancellationToken) is { } download
            ? await GrantAsync(download, cancellationToken) : DeliveryOutcome.NotFound;

    private async Task<DeliveryResult<PreparedDownload>> PrepareAsync(DownloadRow download, CancellationToken ct)
    {
        var grant = await GrantAsync(download, ct);
        if (grant.Value is not { } file) return grant.Outcome;
        if (!await meter.MayStartAsync(file.WorkspaceId, file.DeliveryLimitMb, download.Subject, ct)) return DeliveryOutcome.VisitorDownloadLimit;
        var token = LaunchTokens.Create();
        var expiresAt = clock.GetUtcNow().Add(DownloadTokens.Lifetime);
        downloads.Add(download, SecretTokens.Hash(token), expiresAt);
        await unitOfWork.SaveAsync(SaveConflict.None, ct);
        return DeliveryResult<PreparedDownload>.Ok(new(token, file.Name, file.Bytes, expiresAt));
    }

    private async Task<DeliveryResult<DownloadGrant>> GrantAsync(DownloadRow download, CancellationToken ct)
    {
        if (!delivery.CanServeFiles) return DeliveryOutcome.Unavailable;
        // The terms of a remix keep it on this installation, for its editors too.
        if (await works.FindAsync(download.WorkId, edit: false, ct) is not { RemixCredit: null } work ||
            await releases.FindReleaseAsync(download.WorkId, download.ReleaseId, validatedOnly: true, edit: false, ct) is not { } release)
            return DeliveryOutcome.NotFound;
        int? limitMb;
        if (download.ForEditors)
        {
            if (!await StudioAccess.IsEditorAsync(memberships, work.WorkspaceId, download.Subject, ct)) return DeliveryOutcome.NotFound;
            limitMb = (await entitlements.GetAsync(work.WorkspaceId, ct))?.DeliveryLimitMb;
        }
        else
        {
            var read = await access.ReadAsync(download.WorkId, download.Subject, cancellationToken: ct, approvedNotice: download.ApprovedNotice);
            if (!access.MayDownload(read)) return DeliveryOutcome.NotFound;
            limitMb = read.Entitlement?.DeliveryLimitMb;
        }
        var whole = download.ForEditors && release.SourceBytes > 0;
        return DeliveryResult<DownloadGrant>.Ok(new(release.Id, whole ? ReleasePackages.Source : ReleasePackages.Work,
            $"{work.Slug}-{release.Version}.ayr", whole ? release.SourceBytes : release.PackageBytes, work.WorkspaceId, limitMb,
            download.Subject));
    }
}

/// <summary>
/// <c>GET /api/works/{workId}/license</c>: the text of the license that comes with the active version, for who can see the title's
/// page. Also before they buy it: they should know what they buy. Null when it has none, or one that is no short text.
/// </summary>
public sealed record GetLicenseTextQuery(string? Subject, Guid WorkId) : IRequest<LicenseText?>
{
    public const long MaxBytes = 1024 * 1024;
}

public sealed record LicenseText(Guid ReleaseId, string Path, long Bytes);

public sealed class GetLicenseTextQueryHandler(WorkReadService access, IWorkRepository versions, ILaunchStore files)
    : IRequestHandler<GetLicenseTextQuery, LicenseText?>
{
    public async Task<LicenseText?> Handle(GetLicenseTextQuery request, CancellationToken cancellationToken) =>
        (await access.ReadNoticeAsync(request.WorkId, request.Subject, cancellationToken)).Work is not null &&
        await versions.GetActiveAsync(request.WorkId, cancellationToken) is { Contents.License.File: { } path } active &&
        await files.FindFileAsync(request.WorkId, active.Id, path, cancellationToken) is { Bytes: <= GetLicenseTextQuery.MaxBytes } file &&
        file.Type.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
            ? new(active.Id, path, file.Bytes) : null;
}
