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

/// <summary>What a file of a <see cref="PendingWork"/> is.</summary>
public static class WorkFileKinds
{
    /// <summary>A graphic, the cover of a track, or artwork of a game or story.</summary>
    public const string Picture = "picture";

    /// <summary>The recording of a track.</summary>
    public const string Recording = "recording";

    /// <summary>A ZIP with a web build of a game or story.</summary>
    public const string Build = "build";
}

/// <summary>
/// A file that a work needs. <see cref="Id"/> is the picture, recording or upload it became, once it arrived.
/// <see cref="Role"/> is what a picture is on the page of a game or story: <c>logo</c>, <c>illustration</c> or
/// <c>screenshot</c>.
/// </summary>
public sealed record WorkFile(string Kind, string? AltText = null, string? Caption = null, Guid? Id = null,
    Guid? ClipId = null, int? ClipStartSeconds = null, int? ClipDurationSeconds = null, string? Role = null);

/// <summary>
/// What an assistant wrote about a work and the files it still needs. <see cref="Edition"/> is null for a build and for
/// <see cref="Artwork"/>, the logo and gallery of a game or story, which belong to its listing and make no version.
/// <see cref="DraftOnly"/>: the assistant may not change a title that is published.
/// </summary>
public sealed record WorkPlan(EditionInput? Edition, WorkFile[] Files, string? Version = null, bool DraftOnly = false,
    bool Artwork = false)
{
    /// <summary>Nothing is on its way any more. A new version can keep every file of the one before it.</summary>
    [JsonIgnore]
    public bool Complete => Files.All(file => file.Id is not null);

    /// <summary>The edition with its files, or with stand-ins for those that are missing.</summary>
    public EditionInput? WithFiles()
    {
        var pictures = Files.Where(file => file.Kind == WorkFileKinds.Picture).Select(file => file.Id ?? Guid.NewGuid());
        var recording = Files.FirstOrDefault(file => file.Kind == WorkFileKinds.Recording);
        return Edition is null ? null : Edition with
        {
            MediaIds = [.. pictures],
            AudioId = recording is null ? null : recording.Id ?? Guid.NewGuid(),
            ClipAudioId = recording?.ClipId
        };
    }
}

public enum PendingWorkState
{
    /// <summary>Files are missing.</summary>
    Waiting,

    /// <summary>Every picture and recording arrived. The processor checks them.</summary>
    Checking,

    /// <summary>The build or the artwork arrived. Its upload, or its pictures, say how it goes on.</summary>
    Uploaded,

    Failed
}

/// <summary>
/// A version of a title that an assistant described and whose files are on their way or being checked. It becomes a release
/// with its own ID when they are ready, without anyone waiting for them. Until <see cref="LinkEndsAt"/> whoever has its
/// link may send the files.
/// </summary>
public sealed record PendingWork(Guid Id, Guid GameId, string WorkspaceId, string Kind, string Title, string Subject,
    PendingWorkState State, WorkPlan Plan, string? Problem, DateTimeOffset LinkEndsAt);

/// <summary>How the processor got on with a work's pictures and recording.</summary>
public enum WorkFilesState { Checking, Ready, Failed }

public sealed record PendingWorkCursor(DateTimeOffset CreatedAt, Guid Id);

public interface IPendingWorkStore
{
    /// <summary>
    /// Adds the work. An earlier one of the title that still waits for files goes, and its link ends. Artwork and versions
    /// don't replace each other.
    /// </summary>
    Task<bool> TryAddAsync(PendingWork work, string linkHash, DateTimeOffset now, CancellationToken ct = default);

    Task<PendingWork?> FindAsync(Guid id, CancellationToken ct = default);

    /// <summary>The work whose link this is, unless the link ended.</summary>
    Task<PendingWork?> FindByLinkAsync(string linkHash, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>The same, locked until the current transaction ends.</summary>
    Task<PendingWork?> LockAsync(Guid id, CancellationToken ct = default);

    Task UpdateAsync(PendingWork work, CancellationToken ct = default);

    Task RemoveAsync(Guid id, CancellationToken ct = default);

    /// <summary>The IDs of those in <see cref="PendingWorkState.Checking"/>, oldest first.</summary>
    Task<IReadOnlyList<PendingWorkCursor>> CheckingAsync(PendingWorkCursor? after, int limit, CancellationToken ct = default);

    Task<WorkFilesState> FilesStateAsync(PendingWork work, CancellationToken ct = default);

    /// <summary>The release that the work became.</summary>
    Task<bool> IsReleasedAsync(Guid gameId, Guid id, CancellationToken ct = default);
}

public sealed record StartedWork(PendingWork Work, string Link);

/// <summary>
/// Keeps what an assistant wrote about a title's next version until its files are there. The plan is checked now, so that
/// nobody sends files for something that would be refused.
/// </summary>
public sealed record StartWorkCommand(string Subject, string WorkspaceId, Guid GameId, WorkPlan Plan)
    : IRequest<StudioResult<StartedWork>>;

public sealed class StartWorkCommandValidator : AbstractValidator<StartWorkCommand>
{
    public StartWorkCommandValidator() => RuleFor(x => x.Plan.Version).Must(ReleaseDetails.IsValidVersion)
        .WithMessage(UpdateReleaseDetailsCommandValidator.InvalidVersion);
}

public sealed class StartWorkCommandHandler(IStudioGameStore games, IPendingWorkStore works,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, TimeProvider clock)
    : IRequestHandler<StartWorkCommand, StudioResult<StartedWork>>
{
    public async Task<StudioResult<StartedWork>> Handle(StartWorkCommand request, CancellationToken cancellationToken)
    {
        var (subject, workspaceId, gameId, plan) = request;
        var game = await games.FindAsync(gameId, edit: false, cancellationToken);
        if (game is null || game.WorkspaceId != workspaceId || PublicationKinds.IsNative(game.Kind) != plan.Edition is not null)
            return StudioOutcome.NotFound;
        var decision = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, workspaceId, subject, cancellationToken);
        if (decision != AccessDecision.Allowed) return StudioAccess.Refusal(decision);
        if (game.IsHidden) return StudioOutcome.Hidden;
        // The build of a published title waits until somebody puts it in place.
        if (game.IsPublished && plan.DraftOnly && (plan.Edition is not null || plan.Artwork)) return StudioOutcome.PublishedGameEditForbidden;
        if (plan.WithFiles()?.Validate(game.Kind) is { } wrong) throw new RuleException(400, wrong);

        var now = clock.GetUtcNow();
        var link = SecretTokens.Create(WorkLinks.Prefix);
        var work = new PendingWork(Guid.CreateVersion7(now), gameId, workspaceId, game.Kind, game.Title, subject,
            plan.Complete ? PendingWorkState.Checking : PendingWorkState.Waiting, plan, null, now + WorkLinks.Lifetime);
        if (!await works.TryAddAsync(work, SecretTokens.Hash(link), now, cancellationToken)) return StudioOutcome.UploadsBusy;
        return StudioResult<StartedWork>.Ok(new(work, link));
    }
}

/// <summary>The link that lets a person, or an assistant's shell, send the files of one <see cref="PendingWork"/>.</summary>
public static class WorkLinks
{
    public const string Prefix = "ayrport_send_";

    /// <summary>How long files can be sent.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>How long an assistant can ask what became of the work.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(1);

    /// <summary>In the fragment, so it never reaches a server's logs.</summary>
    public static string Page(string publicUrl, string link) => $"{publicUrl}/send#{link}";
}

/// <summary>The work whose link this is. The link is all that its holder needs, and all that it opens.</summary>
public sealed record FindWorkByLinkQuery(string? Link) : IRequest<PendingWork?>;

public sealed class FindWorkByLinkQueryHandler(IPendingWorkStore works, TimeProvider clock)
    : IRequestHandler<FindWorkByLinkQuery, PendingWork?>
{
    public async Task<PendingWork?> Handle(FindWorkByLinkQuery request, CancellationToken cancellationToken) =>
        SecretTokens.IsWellFormed(request.Link, WorkLinks.Prefix)
            ? await works.FindByLinkAsync(SecretTokens.Hash(request.Link!), clock.GetUtcNow(), cancellationToken) : null;
}

/// <summary>
/// Records what a file of the work became. Null when another one took its place, or the work is gone. With the last file
/// the work waits for the processor.
/// </summary>
public sealed record AttachWorkFileCommand(Guid WorkId, int Index, Guid Id, Guid? ClipId = null) : IRequest<PendingWork?>;

public sealed class AttachWorkFileCommandHandler(IPendingWorkStore works, IUnitOfWork unitOfWork)
    : IRequestHandler<AttachWorkFileCommand, PendingWork?>
{
    public async Task<PendingWork?> Handle(AttachWorkFileCommand request, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken);
        if (await works.LockAsync(request.WorkId, cancellationToken) is not { State: PendingWorkState.Waiting } work ||
            work.Plan.Files[request.Index].Id is not null) return null;
        WorkFile[] files = [.. work.Plan.Files];
        files[request.Index] = files[request.Index] with { Id = request.Id, ClipId = request.ClipId };
        var plan = work.Plan with { Files = files };
        work = work with
        {
            Plan = plan,
            State = !plan.Complete ? PendingWorkState.Waiting
                : plan.Edition is null ? PendingWorkState.Uploaded : PendingWorkState.Checking
        };
        await works.UpdateAsync(work, cancellationToken);
        await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        return work;
    }
}

/// <summary>
/// Makes a release of a work whose pictures and recording are ready, or notes why it can't become one. The person who
/// asked for it needs the right to publish at that moment too. It can run twice at once: the release has the work's ID.
/// </summary>
public sealed record FinishWorkCommand(Guid WorkId) : IRequest;

public sealed class FinishWorkCommandHandler(IPendingWorkStore works, ISender sender) : IRequestHandler<FinishWorkCommand>
{
    public async Task Handle(FinishWorkCommand request, CancellationToken cancellationToken)
    {
        if (await works.FindAsync(request.WorkId, cancellationToken) is not { State: PendingWorkState.Checking } work) return;
        if (await works.IsReleasedAsync(work.GameId, work.Id, cancellationToken))
        {
            await works.RemoveAsync(work.Id, cancellationToken);
            return;
        }
        switch (await works.FilesStateAsync(work, cancellationToken))
        {
            case WorkFilesState.Checking: return;
            case WorkFilesState.Failed:
                await FailAsync(work, "A file couldn't be used. Check its format and send it again.", cancellationToken);
                return;
        }
        var made = await sender.Send(new CreateEditionCommand(work.Subject, work.WorkspaceId, work.GameId,
            work.Plan.WithFiles()!, work.Plan.DraftOnly, new DraftedEdition(work.Id, work.Plan.Version)),
            cancellationToken);
        switch (made.Outcome)
        {
            // Somebody changed the title at that moment. The next round tries again.
            case EditionOutcome.Conflict: return;
            case EditionOutcome.Ok:
                await works.RemoveAsync(work.Id, cancellationToken);
                return;
            default:
                await FailAsync(work, made.Outcome switch
                {
                    EditionOutcome.Invalid => made.Message!,
                    EditionOutcome.StorageFull => "The workspace storage limit has been reached.",
                    EditionOutcome.PublishedGameEditForbidden =>
                        "The title was published meanwhile. Changing it needs publishing permission.",
                    EditionOutcome.Hidden => "A moderator has hidden this title, so it can't change.",
                    _ => "This workspace can't publish the title now."
                }, cancellationToken);
                return;
        }
    }

    private Task FailAsync(PendingWork work, string problem, CancellationToken ct) =>
        works.UpdateAsync(work with { State = PendingWorkState.Failed, Problem = problem }, ct);
}

/// <summary>
/// How a version or the artwork that an assistant or a script sent gets on: <c>Waiting</c> for files, <c>Pending</c>, <c>Processing</c>,
/// <c>Ready</c>, a version with its release, or <c>Failed</c> with the reason.
/// </summary>
public sealed record WorkStatus(Guid Id, string Status, Guid? ReleaseId = null, string? Problem = null,
    PendingWork? Work = null);

/// <summary>For the workspace's editors; null for anything that isn't the title's.</summary>
public sealed record GetWorkStatusQuery(string Subject, string WorkspaceId, Guid GameId, Guid Id) : IRequest<WorkStatus?>;

public sealed class GetWorkStatusQueryHandler(IPendingWorkStore works, IStudioGameStore games, IGameUploadStore uploads,
    IWorkspaceMemberships memberships) : IRequestHandler<GetWorkStatusQuery, WorkStatus?>
{
    public async Task<WorkStatus?> Handle(GetWorkStatusQuery request, CancellationToken cancellationToken)
    {
        var (subject, workspaceId, gameId, id) = request;
        var game = await games.FindAsync(gameId, edit: false, cancellationToken);
        if (game is null || game.WorkspaceId != workspaceId ||
            !await StudioAccess.IsEditorAsync(memberships, workspaceId, subject, cancellationToken)) return null;
        var work = await works.FindAsync(id, cancellationToken);
        if (work is not null && work.GameId != gameId) return null;
        if (work is { State: not PendingWorkState.Uploaded })
            return new(id, work.State switch
            {
                PendingWorkState.Waiting => "Waiting",
                PendingWorkState.Failed => "Failed",
                _ => "Processing"
            }, Problem: work.Problem, Work: work);
        if (work is { Plan.Artwork: true })
            return await works.FilesStateAsync(work, cancellationToken) switch
            {
                WorkFilesState.Ready => new(id, "Ready", Work: work),
                WorkFilesState.Checking => new(id, "Processing", Work: work),
                _ => new(id, "Failed", Problem: "A picture couldn't be used, or somebody removed it meanwhile.", Work: work)
            };
        if (await uploads.GetAsync(work?.Plan.Files[0].Id ?? id, gameId, workspaceId, cancellationToken) is { } upload)
            return new(id, upload.Status, upload.ReleaseId, upload.Detail);
        return await works.IsReleasedAsync(gameId, id, cancellationToken) ? new(id, "Ready", id) : null;
    }
}
