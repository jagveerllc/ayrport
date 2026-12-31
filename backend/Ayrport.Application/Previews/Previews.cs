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

    /// <summary>The names of those that the maker turned off.</summary>
    Task<IReadOnlyList<string>> HiddenAsync(Guid workId, CancellationToken ct);

    /// <summary>False when the active version has no such preview.</summary>
    Task<bool> ShowAsync(Guid workId, string preview, bool shown, DateTimeOffset now, CancellationToken ct);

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

/// <summary>A preview of the active version in Studio.</summary>
/// <param name="Shown">Explore has it while the title is public.</param>
public sealed record StudioPreviewView(string Preview, string Mode, string Title, string? Objective, int Seconds, bool Shown);

/// <summary><c>GET /api/workspaces/{workspaceId}/works/{workId}/previews</c></summary>
public sealed record ListStudioPreviewsQuery(string? Subject, string WorkspaceId, Guid WorkId)
    : IRequest<StudioResult<IReadOnlyList<StudioPreviewView>>>;

/// <summary><c>PUT /api/workspaces/{workspaceId}/works/{workId}/previews/{preview}</c>: shows a preview, or turns it off.</summary>
public sealed record ShowPreviewCommand(string? Subject, string WorkspaceId, Guid WorkId, string Preview, bool Shown,
    bool DraftOnly = false) : IRequest<StudioResult<StudioPreviewView>>;

public sealed class StudioPreviewsHandler(IStudioWorkStore works, IWorkRepository versions, IPreviewStore previews,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, TimeProvider clock)
    : IRequestHandler<ListStudioPreviewsQuery, StudioResult<IReadOnlyList<StudioPreviewView>>>,
      IRequestHandler<ShowPreviewCommand, StudioResult<StudioPreviewView>>
{
    public async Task<StudioResult<IReadOnlyList<StudioPreviewView>>> Handle(ListStudioPreviewsQuery request, CancellationToken ct) =>
        await works.FindAsync(request.WorkId, edit: false, ct) is { } work && work.WorkspaceId == request.WorkspaceId &&
        await StudioAccess.IsEditorAsync(memberships, request.WorkspaceId, request.Subject, ct)
            ? StudioResult<IReadOnlyList<StudioPreviewView>>.Ok(await ListAsync(request.WorkId, ct))
            : StudioOutcome.NotFound;

    public async Task<StudioResult<StudioPreviewView>> Handle(ShowPreviewCommand request, CancellationToken ct)
    {
        if (await works.FindAsync(request.WorkId, edit: false, ct) is not { } work || work.WorkspaceId != request.WorkspaceId)
            return StudioOutcome.NotFound;
        var decision = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, request.WorkspaceId, request.Subject, ct);
        if (decision != AccessDecision.Allowed) return StudioAccess.Refusal(decision);
        if (work.IsHidden) return StudioOutcome.Hidden;
        if (request.DraftOnly && work.IsPublished) return StudioOutcome.PublishedWorkEditForbidden;
        return await previews.ShowAsync(request.WorkId, request.Preview, request.Shown, clock.GetUtcNow(), ct) &&
            (await ListAsync(request.WorkId, ct)).SingleOrDefault(one => one.Preview == request.Preview) is { } view
            ? StudioResult<StudioPreviewView>.Ok(view) : StudioOutcome.NotFound;
    }

    private async Task<IReadOnlyList<StudioPreviewView>> ListAsync(Guid workId, CancellationToken ct)
    {
        if (await versions.GetActiveAsync(workId, ct) is not { Contents.Previews: { Count: > 0 } all }) return [];
        var hidden = await previews.HiddenAsync(workId, ct);
        return [.. all.Select(one => new StudioPreviewView(one.Id, one.Mode, one.Title, one.Objective, one.Seconds,
            !hidden.Contains(one.Id)))];
    }
}
