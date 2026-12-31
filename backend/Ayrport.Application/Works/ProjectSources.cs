using System.Text.Json;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.Works;

public sealed record ProjectOptions(bool Enabled);

/// <summary>The project that a version was made from.</summary>
/// <param name="OutputSha256">Of the file that the server packed from it.</param>
public sealed record ProjectSource(JsonElement Content, string[] Files, Guid Revision, Guid? BaseReleaseId,
    string Compiler, string InputSha256, string OutputSha256, string? RemixCredit = null);

public interface IProjectSources
{
    /// <summary>
    /// Packs the project that the title's editors wrote, exactly as it is at this revision, and sends it to the isolated check like
    /// an upload. The same revision again gives the same upload.
    /// </summary>
    Task<StudioResult<UploadView>> UploadAsync(MakeVersionCommand request, long maxBytes, CancellationToken ct);

    Task<ProjectSource?> FindAsync(Guid workId, Guid releaseId, CancellationToken ct);
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/works/{workId}/versions</c>: a version from the title's project.
/// <paramref name="Revision"/> and <paramref name="ReleaseRevision"/> are of the project that the person sees. What is wrong with
/// the project is a 400 with a sentence.
/// </summary>
public sealed record MakeVersionCommand(string? Subject, string WorkspaceId, Guid WorkId, Guid Revision, long ReleaseRevision)
    : IRequest<StudioResult<UploadView>>;

public sealed class MakeVersionCommandHandler(UploadAccess rights, IProjectSources sources)
    : IRequestHandler<MakeVersionCommand, StudioResult<UploadView>>
{
    public async Task<StudioResult<UploadView>> Handle(MakeVersionCommand request, CancellationToken cancellationToken)
    {
        var access = await rights.LimitAsync(request.Subject, request.WorkspaceId, request.WorkId, cancellationToken, project: true);
        return access.Outcome == StudioOutcome.Ok ? await sources.UploadAsync(request, access.Value, cancellationToken) : access.Outcome;
    }
}

public sealed record GetProjectSource(string? Subject, string WorkspaceId, Guid WorkId, Guid ReleaseId) : IRequest<ProjectSource?>;

public sealed class GetProjectSourceHandler(DraftAccess access, IProjectSources sources)
    : IRequestHandler<GetProjectSource, ProjectSource?>
{
    public async Task<ProjectSource?> Handle(GetProjectSource request, CancellationToken cancellationToken)
    {
        if (await access.OpenAsync(request.WorkspaceId, request.WorkId, request.Subject, cancellationToken)
            is not { } work) return null;
        var source = await sources.FindAsync(request.WorkId, request.ReleaseId, cancellationToken);
        return source is null ? null : source with { RemixCredit = work.RemixCredit };
    }
}
