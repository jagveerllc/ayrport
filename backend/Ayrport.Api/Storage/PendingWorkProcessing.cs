using Ayrport.Application.Works;
using MediatR;

namespace Ayrport.Api.Storage;

/// <summary>
/// Makes releases of the works that came from an assistant, once the processor is done with their pictures and recording
/// (<see cref="FinishWorkCommand"/>). Nobody has to wait for them in a browser.
/// </summary>
public sealed class PendingWorkProcessing(IServiceScopeFactory scopes, ILogger<PendingWorkProcessing> logger) : BackgroundService
{
    private PendingWorkCursor? after;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogError(error, "Works from assistants couldn't be finished"); }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        const int batch = 32;
        IReadOnlyList<PendingWorkCursor> page;
        using (var scope = scopes.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IPendingWorkStore>();
            page = await store.CheckingAsync(after, batch, ct);
            if (page.Count == 0 && after != null) page = await store.CheckingAsync(null, batch, ct);
        }
        // Advance even when a processor is stuck. Revisit unfinished rows on the next pass.
        after = page.Count < batch ? null : page[^1];
        foreach (var (_, id) in page)
        {
            // A scope for each: what one leaves unsaved must not reach the next.
            using var scope = scopes.CreateScope();
            try { await scope.ServiceProvider.GetRequiredService<ISender>().Send(new FinishWorkCommand(id), ct); }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(error, "Work {WorkId} is tried again", id);
            }
        }
    }
}
