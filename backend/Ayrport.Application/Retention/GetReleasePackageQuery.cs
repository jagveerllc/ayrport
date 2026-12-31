using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using FluentValidation;
using MediatR;

namespace Ayrport.Application.Retention;

/// <summary>
/// A validated release's files, which the studio's editors download as a ZIP: their export before the
/// retention policy removes a build, and at any other time. The same access as the studio: Owners, Admins and Members
/// of the work's workspace, with or without a publishing right, the work hidden by a moderator or not; never a retired work.
/// </summary>
public sealed record GetReleasePackageQuery(string? Subject, string WorkspaceId, Guid WorkId, Guid ReleaseId)
    : IRequest<RetentionResult<ReleasePackageFiles>>;

public sealed class GetReleasePackageQueryValidator : AbstractValidator<GetReleasePackageQuery>
{
    public GetReleasePackageQueryValidator()
    {
        RuleFor(x => x.Subject).NotEmpty();
        RuleFor(x => x.WorkspaceId).NotEmpty();
        RuleFor(x => x.WorkId).NotEmpty();
        RuleFor(x => x.ReleaseId).NotEmpty();
    }
}

public sealed class GetReleasePackageQueryHandler(IRetentionStore store, IWorkspaceMemberships memberships)
    : IRequestHandler<GetReleasePackageQuery, RetentionResult<ReleasePackageFiles>>
{
    public async Task<RetentionResult<ReleasePackageFiles>> Handle(GetReleasePackageQuery request,
        CancellationToken cancellationToken)
    {
        if (await store.WorkspaceOfAsync(request.WorkId, cancellationToken) != request.WorkspaceId ||
            !await StudioAccess.IsEditorAsync(memberships, request.WorkspaceId, request.Subject,
                cancellationToken))
            return RetentionResult<ReleasePackageFiles>.NotFound;
        var package = await store.GetPackageAsync(request.WorkId, request.ReleaseId, cancellationToken);
        return package is { Files.Count: > 0 }
            ? RetentionResult<ReleasePackageFiles>.Ok(package)
            : RetentionResult<ReleasePackageFiles>.NotFound;
    }
}
