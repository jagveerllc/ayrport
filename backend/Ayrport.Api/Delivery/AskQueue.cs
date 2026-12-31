using System.Threading.Channels;
using Ayrport.Application.Asks;

namespace Ayrport.Api.Delivery;

/// <inheritdoc cref="IAskQueue"/>
/// <remarks>
/// An ask isn't taken over by another copy of the API, or after a restart: whether the model was already asked is known only here. It is
/// interrupted then, and what was held for it goes back by itself.
/// </remarks>
internal sealed class AskQueue(IServiceScopeFactory scopes, ILogger<AskQueue> log) : BackgroundService, IAskQueue
{
    /// <summary>Most of the time each of them waits for the model.</summary>
    private const int AtOnce = 32;

    private readonly Channel<AskOrder> orders = Channel.CreateUnbounded<AskOrder>();

    public void Add(AskOrder order) => orders.Writer.TryWrite(order);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, AtOnce).Select(_ => WorkAsync(stoppingToken)));

    private async Task WorkAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var order in orders.Reader.ReadAllAsync(ct)) await RunAsync(order, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        // They hear that nothing comes any more.
        while (orders.Reader.TryRead(out var left)) await RunAsync(left, ct);
    }

    private async Task RunAsync(AskOrder order, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AskRun>().RunAsync(order, ct);
        }
        catch (Exception error) { log.LogError(error, "Ask {Ask} couldn't be written down", order.Id); }
    }
}
