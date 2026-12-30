using System.Text.Json.Serialization;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.Gamelets;

public sealed record RevisionView(Guid Id, string Title, string Objective, int DurationSeconds, string? AchievementId,
    string Sha256, DateTimeOffset CreatedAt, string Entry, bool Available, string? BlockedReason = null);
public sealed record GameletView(Guid Id, Guid GameId, string Slug, Guid StateToken, Guid? ActiveRevisionId,
    IReadOnlyList<RevisionView> Revisions);
public sealed record GameletList(int Limit, IReadOnlyList<GameletView> Items, Guid? ReleaseId,
    IReadOnlyList<GameletDeclaration> Declarations,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? RetiredSlugs = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GameletDraft(string? Entry, Guid ReleaseId, string? Slug = null, Guid? StateToken = null);

public enum GameletChange { Create, Revise, Publish, Retire }
public enum GameletResult { Ok, Missing, Forbidden, Offline, Held, Invalid, Limit, Conflict }
public sealed record GameletAnswer(GameletResult Result, GameletView? Item = null)
{
    public static implicit operator GameletAnswer(GameletResult result) => new(result);
}

public sealed record StudioGamelets(string? Subject, string WorkspaceId, Guid GameId, bool Story = false) : IRequest<GameletList?>;
public sealed record ChangeGamelet(string? Subject, string WorkspaceId, Guid GameId, GameletChange Action,
    Guid? GameletId = null, GameletDraft? Draft = null, Guid? StateToken = null, Guid? RevisionId = null, bool Story = false)
    : IRequest<GameletAnswer>;

public interface IGameletStudio
{
    Task<GameletList> ListAsync(Guid gameId, CancellationToken ct);
    Task<GameletAnswer> SaveAsync(ChangeGamelet change, DateTimeOffset now, CancellationToken ct);
}

public sealed class GameletStudioHandler(IGameletStudio store, IStudioGameStore games,
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, TimeProvider clock, StoryOptions stories,
    CreatorMarket? market = null, TitleSales? sales = null)
    : IRequestHandler<StudioGamelets, GameletList?>, IRequestHandler<ChangeGamelet, GameletAnswer>
{
    public const int MaxGamelets = GameletDeclaration.MaxCount;

    public async Task<GameletList?> Handle(StudioGamelets read, CancellationToken ct)
    {
        if (read.Story && !stories.Excerpts || !await StudioAccess.IsEditorAsync(memberships, read.WorkspaceId, read.Subject, ct) ||
            await games.FindAsync(read.GameId, false, ct) is not { } parent || parent.WorkspaceId != read.WorkspaceId ||
            parent.Kind != (read.Story ? "story" : "game"))
            return null;
        return await store.ListAsync(read.GameId, ct);
    }

    public async Task<GameletAnswer> Handle(ChangeGamelet change, CancellationToken ct)
    {
        if (change.Subject is null || change.Story && (!stories.Excerpts ||
            !stories.Uploads && change.Action != GameletChange.Retire &&
                !(change.Action == GameletChange.Publish && change.RevisionId == null))) return GameletResult.Missing;
        var member = await memberships.GetAsync(change.WorkspaceId, change.Subject, ct);
        if (member is null || await games.FindAsync(change.GameId, false, ct) is not { } parent ||
            parent.WorkspaceId != change.WorkspaceId || parent.Kind != (change.Story ? "story" : "game"))
            return GameletResult.Missing;
        var grant = await entitlements.GetAsync(change.WorkspaceId, ct);
        var now = clock.GetUtcNow();
        var decision = GameAccess.CanPublish(change.WorkspaceId, change.Subject, member, grant, now);
        if (decision != AccessDecision.Allowed)
            return decision switch
            {
                AccessDecision.PublisherOffline => GameletResult.Offline,
                AccessDecision.Forbidden => GameletResult.Forbidden,
                _ => GameletResult.Missing
            };

        if (change.Action is GameletChange.Create or GameletChange.Revise &&
            (change.Draft is not { } draft || draft.Entry != (change.Story ? "excerpt" : "project") ||
            draft.ReleaseId == Guid.Empty ||
            (change.Action == GameletChange.Create ? draft.Slug is not { Length: > 0 and <= 64 } : draft.Slug != null)))
            return GameletResult.Invalid;
        var result = await store.SaveAsync(change, now, ct);
        if (result.Result == GameletResult.Ok && parent.CreatorSale && market is not null &&
            (change.Action == GameletChange.Retire || change.Action == GameletChange.Publish && change.RevisionId is null))
            await market.FlushAsync(parent.Id, ct);
        // A paid release waits for its complete set of free previews before it can be sold.
        else if (result.Result == GameletResult.Ok && parent.CreatorSale && change.Action == GameletChange.Publish && sales is not null)
            await sales.FollowAsync(parent, change.Subject, priceOnly: false, ct);
        return result;
    }
}
