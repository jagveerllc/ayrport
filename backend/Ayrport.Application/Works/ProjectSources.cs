using System.Text.Json;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.Works;

public sealed record ProjectOptions(bool Enabled);

public sealed record ProjectRevision(Guid Draft, long Releases, string Mode, Guid? BuildId = null);
public sealed record ProjectSource(JsonElement Content, string[] Files, Guid Revision, Guid? BaseReleaseId,
    string Compiler, string Mode, string InputSha256, string OutputSha256, string? RemixCredit = null);

public interface IProjectSources
{
    Task<StudioResult<UploadView>> UploadAsync(UploadPackageCommand request, ProjectRevision revision, long maxBytes,
        CancellationToken ct);
    Task<ProjectSource?> FindAsync(Guid workId, Guid releaseId, CancellationToken ct);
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
