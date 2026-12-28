using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Api.Storage;

/// <summary>
/// Dispatches credentialless processor Jobs, verifies their output and commits releases, game media and recordings
/// (<see cref="HostedPackageProcessing"/>, <see cref="HostedMediaProcessing"/>, <see cref="AudioProcessing"/>). They share
/// the places that the processor namespace's quota has for Jobs, in the order of <see cref="ProcessingTurns"/>.
/// </summary>
public sealed class HostedProcessingWorker(
    IServiceScopeFactory scopes, HostedPackageProcessing packages, HostedMediaProcessing media,
    TimeProvider clock, ILogger<HostedProcessingWorker> logger, AudioProcessing? tracks = null) : BackgroundService
{
    private DateTimeOffset nextArtifactSweep;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PassAsync(stoppingToken);
                // Once a minute, the upload bucket's leftovers: uploads whose objects outlived their result.
                if (clock.GetUtcNow() >= nextArtifactSweep)
                {
                    nextArtifactSweep = clock.GetUtcNow().AddMinutes(1);
                    await packages.SweepArtifactsAsync(stoppingToken);
                    await media.SweepArtifactsAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Hosted processing loop failed"); }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    /// <summary>
    /// Stops what nobody needs any more and collects what finished, which frees their places, and then fills them until one is
    /// refused.
    /// </summary>
    public async Task PassAsync(CancellationToken ct)
    {
        await media.StopDeletedAsync(ct);
        IReadOnlyList<ProcessingTurn> turns;
        using (var scope = scopes.CreateScope())
            turns = await ProcessingTurns.NextAsync(scope.ServiceProvider.GetRequiredService<AyrportDbContext>(), tracks is not null, 25, ct);
        foreach (var turn in turns)
        {
            var placed = true;
            try
            {
                placed = turn.Kind switch
                {
                    ProcessingKind.Package => await packages.ProcessOneAsync(turn.Id, ct),
                    ProcessingKind.Media => await media.ProcessOneAsync(turn.Id, ct),
                    _ => await tracks!.ProcessAsync(turn.Id, ct)
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (AccountsUnavailableException error)
            { logger.LogWarning(error, "Processing awaits control-plane access checks"); }
            catch (Exception error)
            { logger.LogError(error, "Hosted processing failed for {Kind} {UploadId}", turn.Kind, turn.Id); }
            if (!placed && !turn.Started) return;
        }
    }
}
