using System.Text.Json.Serialization;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.Previews;

public sealed record RevisionView(Guid Id, string Title, string Objective, int DurationSeconds, string? AchievementId,
    string Sha256, DateTimeOffset CreatedAt, string Entry, bool Available, string? BlockedReason = null);
public sealed record PreviewView(Guid Id, Guid WorkId, string Slug, Guid StateToken, Guid? ActiveRevisionId,
    IReadOnlyList<RevisionView> Revisions);
public sealed record PreviewList(int Limit, IReadOnlyList<PreviewView> Items, Guid? ReleaseId,
    IReadOnlyList<PreviewDeclaration> Declarations,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? RetiredSlugs = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PreviewDraft(string? Entry, Guid ReleaseId, string? Slug = null, Guid? StateToken = null);

public enum PreviewChange { Create, Revise, Publish, Retire }
public enum PreviewResult { Ok, Missing, Forbidden, Offline, Held, Invalid, Limit, Conflict }
public sealed record PreviewAnswer(PreviewResult Result, PreviewView? Item = null)
{
    public static implicit operator PreviewAnswer(PreviewResult result) => new(result);
}

public sealed record StudioPreviews(string? Subject, string WorkspaceId, Guid WorkId) : IRequest<PreviewList?>;
public sealed record ChangePreview(string? Subject, string WorkspaceId, Guid WorkId, PreviewChange Action,
    Guid? PreviewId = null, PreviewDraft? Draft = null, Guid? StateToken = null, Guid? RevisionId = null)
    : IRequest<PreviewAnswer>;

public interface IPreviewStudio
{
    Task<PreviewList> ListAsync(Guid workId, CancellationToken ct);
    Task<PreviewAnswer> SaveAsync(ChangePreview change, DateTimeOffset now, CancellationToken ct);
}

public sealed class PreviewStudioHandler(IPreviewStudio store, IStudioWorkStore works,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, TimeProvider clock,
    CreatorMarket? market = null, TitleSales? sales = null)
    : IRequestHandler<StudioPreviews, PreviewList?>, IRequestHandler<ChangePreview, PreviewAnswer>
{
    public const int MaxPreviews = PreviewDeclaration.MaxCount;

    public async Task<PreviewList?> Handle(StudioPreviews read, CancellationToken ct)
    {
        if (!await StudioAccess.IsEditorAsync(memberships, read.WorkspaceId, read.Subject, ct) ||
            await works.FindAsync(read.WorkId, false, ct) is not { } parent || parent.WorkspaceId != read.WorkspaceId)
            return null;
        return await store.ListAsync(read.WorkId, ct);
    }

    public async Task<PreviewAnswer> Handle(ChangePreview change, CancellationToken ct)
    {
        if (change.Subject is null) return PreviewResult.Missing;
        var member = await memberships.GetAsync(change.WorkspaceId, change.Subject, ct);
        if (member is null || await works.FindAsync(change.WorkId, false, ct) is not { } parent ||
            parent.WorkspaceId != change.WorkspaceId)
            return PreviewResult.Missing;
        var grant = await entitlements.GetAsync(change.WorkspaceId, ct);
        var now = clock.GetUtcNow();
        var decision = WorkAccess.CanPublish(change.WorkspaceId, change.Subject, member, grant, now);
        if (decision != AccessDecision.Allowed)
            return decision switch
            {
                AccessDecision.PublisherOffline => PreviewResult.Offline,
                AccessDecision.Forbidden => PreviewResult.Forbidden,
                _ => PreviewResult.Missing
            };

        if (change.Action is PreviewChange.Create or PreviewChange.Revise &&
            (change.Draft is not { } draft || draft.Entry != "project" ||
            draft.ReleaseId == Guid.Empty ||
            (change.Action == PreviewChange.Create ? draft.Slug is not { Length: > 0 and <= 64 } : draft.Slug != null)))
            return PreviewResult.Invalid;
        var result = await store.SaveAsync(change, now, ct);
        if (result.Result == PreviewResult.Ok && parent.CreatorSale && market is not null &&
            (change.Action == PreviewChange.Retire || change.Action == PreviewChange.Publish && change.RevisionId is null))
            await market.FlushAsync(parent.Id, ct);
        // A paid release waits for its complete set of free previews before it can be sold.
        else if (result.Result == PreviewResult.Ok && parent.CreatorSale && change.Action == PreviewChange.Publish && sales is not null)
            await sales.FollowAsync(parent, change.Subject, priceOnly: false, ct);
        return result;
    }
}
