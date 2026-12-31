using Ayrport.Api.Startup;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Retention;
using Ayrport.Application.Works;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Storage;

public static class StorageServiceCollectionExtensions
{
    /// <summary>
    /// Storage (<c>Storage:*</c>), package processing (<c>Processing:*</c>) and the retention policy
    /// (<c>Retention:*</c>). Local storage and local processing run in Development only; the processing worker that
    /// dispatches Jobs is a separate, trusted process.
    /// </summary>
    public static IServiceCollection AddAyrportStorage(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment,
        InstanceConfiguration instance)
    {
        var storage = Bind<StorageOptions>(services, configuration, StorageOptions.SectionName);
        services.AddSingleton<IValidateOptions<StorageOptions>, StorageOptionsValidator>();
        var processing = Bind<ProcessingOptions>(services, configuration, ProcessingOptions.SectionName);
        services.AddSingleton<IValidateOptions<ProcessingOptions>, ProcessingOptionsValidator>();
        Bind<RetentionOptions>(services, configuration, RetentionOptions.SectionName);
        services.AddSingleton<IValidateOptions<RetentionOptions>, RetentionOptionsValidator>();

        // Work media uses the same storage. Uploads need processing as well, exactly as work packages do.
        if (storage.Mode == StorageMode.Gcs)
        {
            services.AddSingleton<GcsWorkStorage>();
            services.AddSingleton<IProcessingStorage>(sp => sp.GetRequiredService<GcsWorkStorage>());
            services.AddSingleton<IWorkMediaStorage>(sp => new GcsWorkMediaStorage(
                sp.GetRequiredService<GcsWorkStorage>(), processing.Mode == ProcessingMode.Job));
        }
        else if (storage.Mode == StorageMode.Local && environment.IsDevelopment())
        {
            services.AddSingleton<StoragePaths>();
            services.AddSingleton(sp => new LocalWorkMediaStorage(
                sp.GetRequiredService<StoragePaths>(), processing.Mode == ProcessingMode.Local));
            services.AddSingleton<IWorkMediaStorage>(sp => sp.GetRequiredService<LocalWorkMediaStorage>());
        }
        else
            services.AddSingleton<IWorkMediaStorage, DisabledWorkMediaStorage>();
        var processUploads = instance.Enabled("processing");
        services.AddSingleton<ReleaseStorage>();
        services.AddSingleton<DraftFileStorage>();
        services.AddSingleton<IDraftFiles>(sp => sp.GetRequiredService<DraftFileStorage>());
        if (processing.WorkerEnabled)
        {
            // A disabled worker retains its health-only role. Never fall through to the API workers.
            if (!processUploads) return services;
            services.AddSingleton<ProcessorJobs>();
            // The worker needs GCS; without it ProcessingOptionsValidator refuses startup with a clear message.
            if (storage.Mode == StorageMode.Gcs)
            {
                services.AddSingleton<HostedPackageProcessing>();
                services.AddSingleton<HostedMediaProcessing>();
            }
            services.AddHostedService<HostedProcessingWorker>();
            return services;
        }
        if (processing.Mode == ProcessingMode.Local && environment.IsDevelopment())
        {
            services.AddSingleton<IMediaProcessorRunner, ChildProcessMediaRunner>();
            services.AddSingleton<LocalMediaProcessing>();
            if (processUploads)
                services.AddHostedService<LocalProcessingWorker>();
            services.AddHostedService<LocalUploadCleanupWorker>();
        }
        if (storage.Mode == StorageMode.Gcs || storage.Mode == StorageMode.Local && environment.IsDevelopment())
        {
            services.AddSingleton<ReleaseFileCleanup>();
            services.AddHostedService<ReleaseCleanupWorker>();
            services.AddSingleton<WorkMediaCleanup>();
            services.AddSingleton<DraftFileCleanup>();
            services.AddHostedService<MediaCleanupWorker>();
        }
        // On the API only; replicas take turns (an advisory lock). With no period set
        // it removes nothing, but still retires the works of workspaces a control plane deleted.
        services.AddSingleton<RetentionSweep>();
        services.AddHostedService<RetentionWorker>();
        return services;
    }

    private static T Bind<T>(IServiceCollection services, IConfiguration configuration, string sectionName)
        where T : class, new()
    {
        var section = configuration.GetSection(sectionName);
        services.AddOptions<T>().Bind(section).ValidateOnStart();
        return section.Get<T>() ?? new T();
    }
}
