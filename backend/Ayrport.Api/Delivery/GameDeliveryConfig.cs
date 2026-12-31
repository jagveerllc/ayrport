using Ayrport.Api.Storage;
using Ayrport.Application.Delivery;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Delivery;

/// <summary>
/// <see cref="IGameDeliveryConfig"/> from <c>GameDelivery:Enabled</c> and <c>Storage:Mode</c>: local storage keeps
/// release files under <c>Storage:Root</c>, where a missing one is unavailable; a bucket is trusted to hold what a
/// release lists.
/// </summary>
public sealed class GameDeliveryConfig(
    GameDeliverySettings delivery, IOptions<StorageOptions> storage, IServiceProvider services) : IGameDeliveryConfig
{
    public bool Enabled => delivery.Enabled;

    public bool CanServeFiles => storage.Value.Mode is StorageMode.Local or StorageMode.Gcs;

    public bool HasFile(Guid releaseId, string path) =>
        storage.Value.Mode != StorageMode.Local || File.Exists(LocalPath(services, releaseId, path));

    public bool IsEngineFile(string sha256) => delivery.SharedLibraries.ContainsKey(sha256);

    public bool HasTrack(Guid audioId) => HasObject(AudioStorage.Key(audioId, "stream.mp3"));

    public bool HasGraphic(Guid mediaId, bool svg) =>
        HasObject(GameMediaKeys.Rendition(mediaId, "full", svg)) && HasObject(GameMediaKeys.Rendition(mediaId, "preview"));

    private bool HasObject(string key) => storage.Value.Mode != StorageMode.Local ||
        File.Exists(Path.Combine(services.GetRequiredService<StoragePaths>().Root, key));

    /// <summary>Where local storage keeps a release's file.</summary>
    public static string LocalPath(IServiceProvider services, Guid releaseId, string path) =>
        Path.Combine(services.GetRequiredService<StoragePaths>().Release(releaseId),
            path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Where local storage keeps a release file's Brotli copy (<see cref="ReleaseEncodings"/>).</summary>
    public static string LocalEncodedPath(IServiceProvider services, Guid releaseId, string path) =>
        ReleaseEncodings.LocalPath(services.GetRequiredService<StoragePaths>(), releaseId, path);
}
