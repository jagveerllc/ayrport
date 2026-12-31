using Ayrport.Api.Storage;
using Ayrport.Application.Delivery;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Delivery;

/// <summary>
/// <see cref="IWorkDeliveryConfig"/> from <c>WorkDelivery:Enabled</c> and <c>Storage:Mode</c>: local storage keeps
/// release files under <c>Storage:Root</c>, where a missing one is unavailable; a bucket is trusted to hold what a
/// release lists.
/// </summary>
public sealed class WorkDeliveryConfig(
    WorkDeliverySettings delivery, IOptions<StorageOptions> storage, IServiceProvider services) : IWorkDeliveryConfig
{
    public bool Enabled => delivery.Enabled;

    public bool CanServeFiles => storage.Value.Mode is StorageMode.Local or StorageMode.Gcs;

    public bool HasFile(Guid releaseId, string path) =>
        storage.Value.Mode != StorageMode.Local || File.Exists(LocalPath(services, releaseId, path));

    public IReadOnlyCollection<string> EngineFiles { get; } = [.. delivery.SharedLibraries.Keys];

    /// <summary>Where local storage keeps a release's file.</summary>
    public static string LocalPath(IServiceProvider services, Guid releaseId, string path) =>
        Path.Combine(services.GetRequiredService<StoragePaths>().Release(releaseId),
            path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Where local storage keeps a release file's Brotli copy (<see cref="ReleaseEncodings"/>).</summary>
    public static string LocalEncodedPath(IServiceProvider services, Guid releaseId, string path) =>
        ReleaseEncodings.LocalPath(services.GetRequiredService<StoragePaths>(), releaseId, path);
}
