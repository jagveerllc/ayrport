using System.Data;
using System.Text.Json.Serialization;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Application.Works;

/// <summary>What a file of a <see cref="PendingVersion"/> is.</summary>
public static class VersionFileKinds
{
    public const string Picture = "picture";
    public const string Build = "build";
}

/// <summary>One listing picture or the complete artifact ZIP.</summary>
public sealed record VersionFile(string Kind, string? AltText = null, string? Caption = null, Guid? Id = null,
    string? Role = null);

public sealed record VersionPlan(VersionFile[] Files, string? Version = null, bool DraftOnly = false, bool Artwork = false)
{
    [JsonIgnore]
    public bool Complete => Files.All(file => file.Id is not null);
}

public enum PendingVersionState
{
    /// <summary>Files are missing.</summary>
    Waiting,

    /// <summary>The build or the artwork arrived. Its upload, or its pictures, say how it goes on.</summary>
    Uploaded,

    Failed
}

/// <summary>
/// A version of a title that an assistant described and whose files are on their way or being checked. It becomes a release
/// with its own ID when they are ready, without anyone waiting for them. Until <see cref="LinkEndsAt"/> whoever has its
/// link may send the files.
/// </summary>
public sealed record PendingVersion(Guid Id, Guid WorkId, string WorkspaceId, string Title, string Subject,
    PendingVersionState State, VersionPlan Plan, string? Problem, DateTimeOffset LinkEndsAt);

/// <summary>How the processor got on with the pictures of a version.</summary>
public enum VersionFilesState { Checking, Ready, Failed }

public interface IPendingVersionStore
{
    /// <summary>
    /// Adds the version. An earlier one of the title that still waits for files goes, and its link ends. Artwork and versions
    /// don't replace each other.
    /// </summary>
    Task<bool> TryAddAsync(PendingVersion version, string linkHash, DateTimeOffset now, CancellationToken ct = default);

    Task<PendingVersion?> FindAsync(Guid id, CancellationToken ct = default);

    /// <summary>The version whose link this is, unless the link ended.</summary>
    Task<PendingVersion?> FindByLinkAsync(string linkHash, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>The same, locked until the current transaction ends.</summary>
    Task<PendingVersion?> LockAsync(Guid id, CancellationToken ct = default);

    Task UpdateAsync(PendingVersion version, CancellationToken ct = default);

    Task RemoveAsync(Guid id, CancellationToken ct = default);

    Task<VersionFilesState> FilesStateAsync(PendingVersion version, CancellationToken ct = default);

    /// <summary>The release that the version became.</summary>
    Task<bool> IsReleasedAsync(Guid workId, Guid id, CancellationToken ct = default);
}

public sealed record StartedVersion(PendingVersion Version, string Link);

/// <summary>
/// Keeps what an assistant wrote about a title's next version until its files are there. The plan is checked now, so that
/// nobody sends files for something that would be refused.
/// </summary>
public sealed record StartVersionCommand(string Subject, string WorkspaceId, Guid WorkId, VersionPlan Plan)
    : IRequest<StudioResult<StartedVersion>>;

public sealed class StartVersionCommandValidator : AbstractValidator<StartVersionCommand>
{
    public StartVersionCommandValidator() => RuleFor(x => x.Plan.Version).Must(ReleaseDetails.IsValidVersion)
        .WithMessage(UpdateReleaseDetailsCommandValidator.InvalidVersion);
}

public sealed class StartVersionCommandHandler(IStudioWorkStore works, IPendingVersionStore versions,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, TimeProvider clock)
    : IRequestHandler<StartVersionCommand, StudioResult<StartedVersion>>
{
    public async Task<StudioResult<StartedVersion>> Handle(StartVersionCommand request, CancellationToken cancellationToken)
    {
        var (subject, workspaceId, workId, plan) = request;
        var work = await works.FindAsync(workId, edit: false, cancellationToken);
        if (work is null || work.WorkspaceId != workspaceId)
            return StudioOutcome.NotFound;
        var decision = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, workspaceId, subject, cancellationToken);
        if (decision != AccessDecision.Allowed) return StudioAccess.Refusal(decision);
        if (work.IsHidden) return StudioOutcome.Hidden;
        // The build of a published title waits until somebody puts it in place.
        if (work.IsPublished && plan.DraftOnly && plan.Artwork) return StudioOutcome.PublishedWorkEditForbidden;
        if (plan.Files.Length == 0 || plan.Files.Any(file => file.Id is not null) ||
            (plan.Artwork ? plan.Files.Any(file => file.Kind != VersionFileKinds.Picture)
                : plan.Files is not [{ Kind: VersionFileKinds.Build }]))
            throw new RuleException(400, "Send one artifact ZIP or listing pictures.");

        var now = clock.GetUtcNow();
        var link = SecretTokens.Create(VersionLinks.Prefix);
        var version = new PendingVersion(Guid.CreateVersion7(now), workId, workspaceId, work.Title, subject,
            PendingVersionState.Waiting, plan, null, now + VersionLinks.Lifetime);
        if (!await versions.TryAddAsync(version, SecretTokens.Hash(link), now, cancellationToken)) return StudioOutcome.UploadsBusy;
        return StudioResult<StartedVersion>.Ok(new(version, link));
    }
}

/// <summary>The link that lets a person, or an assistant's shell, send the files of one <see cref="PendingVersion"/>.</summary>
public static class VersionLinks
{
    public const string Prefix = "ayrport_send_";

    /// <summary>How long files can be sent.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>How long an assistant can ask what became of the version.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(1);

    /// <summary>In the fragment, so it never reaches a server's logs.</summary>
    public static string Page(string publicUrl, string link) => $"{publicUrl}/send#{link}";
}

/// <summary>The version whose link this is. The link is all that its holder needs, and all that it opens.</summary>
public sealed record FindVersionByLinkQuery(string? Link) : IRequest<PendingVersion?>;

public sealed class FindVersionByLinkQueryHandler(IPendingVersionStore versions, TimeProvider clock)
    : IRequestHandler<FindVersionByLinkQuery, PendingVersion?>
{
    public async Task<PendingVersion?> Handle(FindVersionByLinkQuery request, CancellationToken cancellationToken) =>
        SecretTokens.IsWellFormed(request.Link, VersionLinks.Prefix)
            ? await versions.FindByLinkAsync(SecretTokens.Hash(request.Link!), clock.GetUtcNow(), cancellationToken) : null;
}

/// <summary>
/// Records what a file of the version became. Null when another one took its place, or the version is gone.
/// </summary>
public sealed record AttachVersionFileCommand(Guid VersionId, int Index, Guid Id) : IRequest<PendingVersion?>;

public sealed class AttachVersionFileCommandHandler(IPendingVersionStore versions, IUnitOfWork unitOfWork)
    : IRequestHandler<AttachVersionFileCommand, PendingVersion?>
{
    public async Task<PendingVersion?> Handle(AttachVersionFileCommand request, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken);
        if (await versions.LockAsync(request.VersionId, cancellationToken) is not { State: PendingVersionState.Waiting } version ||
            version.Plan.Files[request.Index].Id is not null) return null;
        VersionFile[] files = [.. version.Plan.Files];
        files[request.Index] = files[request.Index] with { Id = request.Id };
        var plan = version.Plan with { Files = files };
        version = version with
        {
            Plan = plan,
            State = plan.Complete ? PendingVersionState.Uploaded : PendingVersionState.Waiting
        };
        await versions.UpdateAsync(version, cancellationToken);
        await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        return version;
    }
}

/// <summary>
/// How a version or the artwork that an assistant or a script sent gets on: <c>Waiting</c> for files, <c>Pending</c>, <c>Processing</c>,
/// <c>Ready</c>, a version with its release, or <c>Failed</c> with the reason.
/// </summary>
public sealed record VersionStatus(Guid Id, string Status, Guid? ReleaseId = null, string? Problem = null,
    PendingVersion? Version = null);

/// <summary>For the workspace's editors; null for anything that isn't the title's.</summary>
public sealed record GetVersionStatusQuery(string Subject, string WorkspaceId, Guid WorkId, Guid Id) : IRequest<VersionStatus?>;

public sealed class GetVersionStatusQueryHandler(IPendingVersionStore versions, IStudioWorkStore works, IWorkUploadStore uploads,
    IWorkspaceMemberships memberships) : IRequestHandler<GetVersionStatusQuery, VersionStatus?>
{
    public async Task<VersionStatus?> Handle(GetVersionStatusQuery request, CancellationToken cancellationToken)
    {
        var (subject, workspaceId, workId, id) = request;
        var work = await works.FindAsync(workId, edit: false, cancellationToken);
        if (work is null || work.WorkspaceId != workspaceId ||
            !await StudioAccess.IsEditorAsync(memberships, workspaceId, subject, cancellationToken)) return null;
        var version = await versions.FindAsync(id, cancellationToken);
        if (version is not null && version.WorkId != workId) return null;
        if (version is { State: not PendingVersionState.Uploaded })
            return new(id, version.State.ToString(), Problem: version.Problem, Version: version);
        if (version is { Plan.Artwork: true })
            return await versions.FilesStateAsync(version, cancellationToken) switch
            {
                VersionFilesState.Ready => new(id, "Ready", Version: version),
                VersionFilesState.Checking => new(id, "Processing", Version: version),
                _ => new(id, "Failed", Problem: "A picture couldn't be used, or somebody removed it meanwhile.", Version: version)
            };
        if (await uploads.GetAsync(version?.Plan.Files[0].Id ?? id, workId, workspaceId, cancellationToken) is { } upload)
            return new(id, upload.Status, upload.ReleaseId, upload.Detail);
        return await versions.IsReleasedAsync(workId, id, cancellationToken) ? new(id, "Ready", id) : null;
    }
}
