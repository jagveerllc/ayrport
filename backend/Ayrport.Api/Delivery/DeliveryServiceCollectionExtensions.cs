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
    /// Work delivery (<c>WorkDelivery:*</c>): per-launch content origins, launches and the download meter behind the
    /// delivery handlers, launch cleanup, and a startup warning when work
    /// origins share the app's site.
    /// </summary>
    public static IServiceCollection AddAyrportWorkDelivery(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<WorkDeliveryOptions>()
            .Bind(configuration.GetSection(WorkDeliveryOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<WorkDeliveryOptions>, WorkDeliveryOptionsValidator>();
        services.AddSingleton<WorkDeliverySettings>();
        services.AddSingleton<LaunchPages>();
        services.AddSingleton<SharedLibraryStore>();
        services.AddSingleton<DeliveryHealth>();
        services.TryAddSingleton<VisitorShares>();
        services.TryAddSingleton<DownloadMeter>();
        services.AddScoped<ReleaseFiles>();
        services.AddScoped<WorkspaceDownloads>();
        services.AddScoped<IDeliveryMeter, VisitorDownloads>();
        services.AddScoped<IWorkDeliveryConfig, WorkDeliveryConfig>();
        services.AddScoped<ILaunchStore, LaunchStore>();
        services.AddScoped<IDownloadStore, DownloadStore>();
        services.AddSingleton<ArtifactTestFiles>();
        if (ProcessingOptions.IsWorker(configuration)) return services;
        services.AddDownloads();
        services.AddHostedService(provider => provider.GetRequiredService<DeliveryHealth>());
        services.AddHostedService<ExpiredDataWorker>();
        services.AddHostedService<WorkOriginSiteWarning>();
        return services;
    }
}
