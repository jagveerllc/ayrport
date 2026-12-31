using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime.Accounts;

namespace Ayrport.Application.Access;

/// <summary>
/// Public artifacts in a <see cref="CatalogSorts">sort</see> (popular this week by default), each checked against its publisher's current availability and delivery allowance, and whether the viewer may see them. Reads on in batches after the last
/// title it read, so a page deep in the catalog costs what the first one does.
/// </summary>
public sealed class CatalogService(
    IWorkRepository works, IWorkspaceEntitlements entitlements, IMakers makers, TimeProvider clock,
    IWorkspaceDeliveryUsage? deliveryUsage = null,
    Purchases? purchases = null, CreatorMarket? market = null, WorkReadService? access = null)
{
    public const int PageSize = 24;

    /// <summary>The most titles that join the last full page instead of being a page of their own.</summary>
    public const int MaxRest = 6;

    private const int Batch = 100;

    /// <summary>The page after <paramref name="after"/>: <see cref="PageSize"/> titles, or a few more when they are the last.</summary>
    public async Task<ListPage<WorkDetails>> PageAsync(string? viewer, CatalogCursor? after = null, CatalogSearch? search = null,
        string? sort = null, CancellationToken ct = default)
    {
        var found = await ListAsync(viewer, PageSize + MaxRest + 1, after, search, sort, ct);
        var last = found.Count <= PageSize + MaxRest;
        return new((last ? found : found.Take(PageSize)).Select(c => c.Work).ToList(),
            last ? null : found[PageSize - 1].Cursor.Token(search?.Category, sort));
    }

    /// <summary>The first <paramref name="count"/> titles after <paramref name="after"/>.</summary>
    /// <param name="viewer">Who is looking; null for a visitor.</param>
    public async Task<IReadOnlyList<CatalogCandidate>> ListAsync(string? viewer, int count, CatalogCursor? after = null,
        CatalogSearch? search = null, string? sort = null, CancellationToken ct = default)
    {
        var order = CatalogOrder.For(sort, clock.GetUtcNow());
        var result = new List<CatalogCandidate>(count);
        while (result.Count < count)
        {
            // Most candidates are eligible, so one batch usually fills the page.
            var candidates = await works.ListCatalogCandidatesAsync(viewer, order, after, Batch, search, ct);
            if (candidates.Count == 0) break;
            var workspaces = candidates.Select(c => c.Work.Access.WorkspaceId).Distinct(StringComparer.Ordinal).ToArray();
            var states = await entitlements.GetManyAsync(workspaces, ct);
            var seen = await makers.FindAsync(workspaces, viewer, ct);
            var usage = deliveryUsage is null ? null : await deliveryUsage.GetManyAsync(states.Keys.ToArray(), ct);
            foreach (var candidate in candidates)
            {
                var work = candidate.Work;
                if (work.Rating.IsMature && search?.IncludeMature != true) continue;
                // Editors can play many audiences. Never surface drafts or invited works here.
                if (work.Access.Audience != WorkAudience.Public ||
                    work.RemixCredit is not null && (work.Binding is not null || purchases.Sells(work.Access.Id))) continue;
                states.TryGetValue(work.Access.WorkspaceId, out var state);
                var maker = seen.GetValueOrDefault(work.Access.WorkspaceId);
                var player = new PlayerContext(viewer, null, null, SeesMaker: maker is not null);
                if (WorkAccess.CanPlay(work.Access, state, player,
                    clock.GetUtcNow()) == AccessDecision.Allowed &&
                    state?.HasDeliveryLeft(usage?.GetValueOrDefault(work.Access.WorkspaceId) ?? 0) == true)
                    result.Add(candidate with
                    {
                        Work = work with { Maker = maker?.NextTo(work.Access.Audience) }
                    });
                if (result.Count == count) break;
            }
            if (candidates.Count < Batch) break;
            after = candidates[^1].Cursor;
        }
        var unbought = await purchases.UnboughtAsync(result.Where(c => !c.Work.Rating.IsMature).Select(c => c.Work.Access.Id), viewer, ct, market, access: access);
        return unbought.Count == 0 ? result : result.ConvertAll(c => c with
        {
            Work = c.Work with { Purchase = unbought.GetValueOrDefault(c.Work.Access.Id) }
        });
    }
}
