using Ayrport.Api.Storage;
using Ayrport.Application.Delivery;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.Downloads;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Delivery;

public static class DeliveryServiceCollectionExtensions
{
    /// <summary>
    /// Game delivery (<c>GameDelivery:*</c>): per-launch content origins, launches and the download meter behind the
    /// delivery handlers, launch cleanup, and a startup warning when game
    /// origins share the app's site.
    /// </summary>
    public static IServiceCollection AddAyrportGameDelivery(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<GameDeliveryOptions>()
            .Bind(configuration.GetSection(GameDeliveryOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<GameDeliveryOptions>, GameDeliveryOptionsValidator>();
        services.AddSingleton<GameDeliverySettings>();
        services.AddSingleton<SharedLibraryStore>();
        services.AddSingleton<DeliveryHealth>();
        services.TryAddSingleton<VisitorShares>();
        services.TryAddSingleton<DownloadMeter>();
        services.AddScoped<ReleaseFiles>();
        services.AddScoped<WorkspaceDownloads>();
        services.AddScoped<IDeliveryMeter, VisitorDownloads>();
        services.AddScoped<IGameDeliveryConfig, GameDeliveryConfig>();
        services.AddScoped<ILaunchStore, LaunchStore>();
        if (ProcessingOptions.IsWorker(configuration)) return services;
        services.AddDownloads();
        services.AddHostedService(provider => provider.GetRequiredService<DeliveryHealth>());
        services.AddHostedService<ExpiredDataWorker>();
        services.AddHostedService<GameOriginSiteWarning>();
        return services;
    }
}
