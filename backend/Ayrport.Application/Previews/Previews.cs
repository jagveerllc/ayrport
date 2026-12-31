using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using MediatR;

namespace Ayrport.Application.Previews;

/// <summary>
/// What Ayrport keeps about the previews of a title: which of them its maker turned off, and who won them. What a preview is stands
/// in the version's file. It is the same preview in every version that has one by its name.
/// </summary>
public interface IPreviewStore
{
    /// <summary>The active version has it, and its maker didn't turn it off.</summary>
    Task<bool> IsShownAsync(Guid workId, string preview, CancellationToken ct);

    /// <summary>The names of those that the maker turned off, in whichever version.</summary>
    Task<IReadOnlyList<string>> HiddenAsync(Guid workId, CancellationToken ct);

    /// <summary>Shows a preview of this version or turns it off, also before the version is the active one.</summary>
    Task ShowAsync(Guid workId, Guid releaseId, WorkPreview preview, bool shown, DateTimeOffset now, CancellationToken ct);

    /// <summary>
    /// The person won what this launch opened. Null when it opened no preview of a public title that is still shown, or not for this
    /// person, or they never got to it.
    /// </summary>
    Task<PreviewWin?> WinAsync(Guid workId, Guid launchId, string subject, DateTimeOffset now, CancellationToken ct);

    /// <summary>Which of these previews of the title the person has won.</summary>
    Task<PreviewProgress> ProgressAsync(Guid workId, IReadOnlyList<string> challenges, string subject, CancellationToken ct);
}

public sealed record PreviewProgress(Guid WorkId, IReadOnlyList<Guid> CompletedIds, int Total);
public sealed record PreviewWin(Guid PreviewId, bool Completed, bool FirstWin);

/// <summary>
/// <c>POST /api/works/{workId}/launches/{launchId}/won</c>: a challenge said that it was won. That is what the work says, and proves
/// nothing.
/// </summary>
public sealed record WinPreviewCommand(string Subject, Guid WorkId, Guid LaunchId) : IRequest<PreviewWin?>;

/// <summary><c>GET /api/works/{workId}/previews/progress</c>: how many of the title's challenges the person has won.</summary>
public sealed record ReadPreviewProgressQuery(string Subject, Guid WorkId) : IRequest<PreviewProgress?>;

public sealed class PreviewProgressHandler(WorkReadService access, IWorkRepository works, IPreviewStore previews, TimeProvider clock)
    : IRequestHandler<WinPreviewCommand, PreviewWin?>, IRequestHandler<ReadPreviewProgressQuery, PreviewProgress?>
{
    public async Task<PreviewWin?> Handle(WinPreviewCommand request, CancellationToken ct) =>
        await IsPublicAsync(request.WorkId, request.Subject, ct)
            ? await previews.WinAsync(request.WorkId, request.LaunchId, request.Subject, clock.GetUtcNow(), ct) : null;

    public async Task<PreviewProgress?> Handle(ReadPreviewProgressQuery request, CancellationToken ct) =>
        await IsPublicAsync(request.WorkId, request.Subject, ct) && await works.GetActiveAsync(request.WorkId, ct) is { } active
            ? await previews.ProgressAsync(request.WorkId,
                [.. active.Contents.Previews.Where(preview => preview.IsChallenge).Select(preview => preview.Id)], request.Subject, ct)
            : null;

    private async Task<bool> IsPublicAsync(Guid workId, string subject, CancellationToken ct) =>
        (await access.ReadSampleAsync(workId, subject, preview: false, toPlay: false, ct)).Work?.Access.Audience == WorkAudience.Public;
}

/// <summary>A preview of a version in Studio.</summary>
/// <param name="Shown">Explore has it while this version is the active one of a public title.</param>
public sealed record StudioPreviewView(string Preview, string Mode, string Title, string? Objective, int Seconds, bool Shown);

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/works/{workId}/previews</c>: those of a version. Without one, of the active or else the newest.
/// </summary>
public sealed record ListStudioPreviewsQuery(string? Subject, string WorkspaceId, Guid WorkId, Guid? ReleaseId = null)
    : IRequest<StudioResult<IReadOnlyList<StudioPreviewView>>>;

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/works/{workId}/previews/{preview}</c>: shows a preview, or turns it off, in every version that
/// has it by this name. The version is chosen as in <see cref="ListStudioPreviewsQuery"/>.
/// </summary>
public sealed record ShowPreviewCommand(string? Subject, string WorkspaceId, Guid WorkId, string Preview, bool Shown,
    bool DraftOnly = false, Guid? ReleaseId = null) : IRequest<StudioResult<StudioPreviewView>>;

public sealed class StudioPreviewsHandler(IStudioWorkStore works, IWorkReleaseStore releases, IPreviewStore previews,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, TimeProvider clock)
    : IRequestHandler<ListStudioPreviewsQuery, StudioResult<IReadOnlyList<StudioPreviewView>>>,
      IRequestHandler<ShowPreviewCommand, StudioResult<StudioPreviewView>>
{
    public async Task<StudioResult<IReadOnlyList<StudioPreviewView>>> Handle(ListStudioPreviewsQuery request, CancellationToken ct)
    {
        if (await StudioViewers.FindAsync(works, memberships, request.Subject, request.WorkspaceId, request.WorkId, edit: false, ct)
            is not { } work) return StudioOutcome.NotFound;
        var version = await StudioViewers.VersionAsync(releases, work, request.ReleaseId, ct);
        if (version is null && request.ReleaseId is not null) return StudioOutcome.ReleaseNotFound;
        if (version?.Contents?.Previews is not { Count: > 0 } all) return StudioResult<IReadOnlyList<StudioPreviewView>>.Ok([]);
        var hidden = await previews.HiddenAsync(request.WorkId, ct);
        return StudioResult<IReadOnlyList<StudioPreviewView>>.Ok([.. all.Select(one => View(one, !hidden.Contains(one.Id)))]);
    }

    public async Task<StudioResult<StudioPreviewView>> Handle(ShowPreviewCommand request, CancellationToken ct)
    {
        if (await works.FindAsync(request.WorkId, edit: false, ct) is not { } work || work.WorkspaceId != request.WorkspaceId)
            return StudioOutcome.NotFound;
        var decision = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, request.WorkspaceId, request.Subject, ct);
        if (decision != AccessDecision.Allowed) return StudioAccess.Refusal(decision);
        if (work.IsHidden) return StudioOutcome.Hidden;
        if (request.DraftOnly && work.IsPublished) return StudioOutcome.PublishedWorkEditForbidden;
        if (await StudioViewers.VersionAsync(releases, work, request.ReleaseId, ct) is not { Contents: { } contents } version)
            return request.ReleaseId is null ? StudioOutcome.NotFound : StudioOutcome.ReleaseNotFound;
        if (contents.Previews.SingleOrDefault(one => one.Id == request.Preview) is not { } preview) return StudioOutcome.NotFound;
        await previews.ShowAsync(request.WorkId, version.Id, preview, request.Shown, clock.GetUtcNow(), ct);
        return StudioResult<StudioPreviewView>.Ok(View(preview, request.Shown));
    }

    private static StudioPreviewView View(WorkPreview preview, bool shown) =>
        new(preview.Id, preview.Mode, preview.Title, preview.Objective, preview.Seconds, shown);
}
