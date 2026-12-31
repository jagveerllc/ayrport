using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Storage;

/// <summary>
/// Takes a workspace's titles offline when Accounts says that it may no longer publish. A page and the new position are
/// saved together, and the position is a concurrency token, so a restart or a second replica repeats nothing.
/// </summary>
public sealed class ServingLossConsumer(IServiceScopeFactory scopes, AccountsTransport accounts, AppInstance app,
    TimeProvider clock, ILogger<ServingLossConsumer> logger) : BackgroundService
{
    private const string Feed = "serving-loss";
    private const int PageSize = 100;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await ConsumeOnceAsync(stoppingToken) == PageSize) continue;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Reading which workspaces lost their right to publish failed. It is tried again");
            }
            await Task.Delay(Pause, clock, stoppingToken);
        }
    }

    /// <returns>How many events were applied.</returns>
    public async Task<int> ConsumeOnceAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var cursor = await db.FindAsync<FeedCursor>([Feed], ct) ?? db.Add(new FeedCursor { Feed = Feed }).Entity;
        // Asked before the transaction, so that no row stays locked while Accounts answers.
        var events = await ReadAsync(cursor.Position, ct);
        if (events.Count == 0) return 0;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var loss in events)
        {
            // A workspace that has its right back can publish again while an older loss is still on its way.
            var effective = loss.EffectiveAt.ToUniversalTime();
            var now = clock.GetUtcNow();
            var offline = await db.Works.Where(g => g.WorkspaceId == loss.WorkspaceId && g.IsPublished &&
                    (g.PublishedAt == null || g.PublishedAt <= effective))
                .ExecuteUpdateAsync(set => set.SetProperty(g => g.IsPublished, false).SetProperty(g => g.UpdatedAt, now), ct);
            if (offline > 0)
                logger.LogInformation("Took {Count} titles of workspace {WorkspaceId} offline (event {EventId})", offline, loss.WorkspaceId, loss.Id);
        }
        cursor.Position = events[^1].Id;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return events.Count;
    }

    /// <summary>Checked as a whole, so a broken page takes nothing offline and nothing is skipped.</summary>
    private async Task<IReadOnlyList<ServingLoss>> ReadAsync(long after, CancellationToken ct)
    {
        var page = await accounts.SendAsync<Page>(HttpMethod.Get, $"v1/entitlements/events?after={after}&limit={PageSize}", null, ct);
        var position = after;
        foreach (var loss in page.Events ?? throw Broken())
        {
            if (loss.Id <= position || string.IsNullOrEmpty(loss.WorkspaceId) || loss.Product != app.Id ||
                loss.Kind != "serving_lost" || loss.EffectiveAt == default)
                throw Broken();
            position = loss.Id;
        }
        return page.Events.Count <= PageSize && page.NextCursor == position ? page.Events : throw Broken();

        AccountsUnavailableException Broken() => new(new HttpRequestException($"Accounts sent an unreadable list of ended rights after {after}."));
    }

    private sealed record Page(IReadOnlyList<ServingLoss>? Events, long NextCursor);

    private sealed record ServingLoss(long Id, string? WorkspaceId, string? Product, string? Kind, DateTimeOffset EffectiveAt);
}
