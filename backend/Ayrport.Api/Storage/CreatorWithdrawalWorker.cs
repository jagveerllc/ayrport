using Ayrport.Application.Access;

namespace Ayrport.Api.Storage;

/// <summary>Leased, release-specific notices survive a process restart or an unavailable Accounts service.</summary>
public sealed class CreatorWithdrawalWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<CreatorWithdrawalWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var checkConfiguration = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var market = scope.ServiceProvider.GetRequiredService<CreatorMarket>();
                if (checkConfiguration)
                {
                    await market.WithdrawDisabledAsync(stoppingToken);
                    checkConfiguration = false;
                }
                await market.FlushAsync(null, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Unable to process creator listing withdrawals");
            }
            await Task.Delay(TimeSpan.FromSeconds(15), clock, stoppingToken);
        }
    }
}
