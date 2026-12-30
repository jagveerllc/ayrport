using Ayrport.Application.Media;
using Ayrport.Application.Works;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Storage;

/// <summary>Only re-encoded MP3s ever go into the release bucket. The two temporary objects use
/// independent, one-job signed URLs on the processor boundary.</summary>
public sealed class AudioStorage(IServiceProvider services, IOptions<StorageOptions> options,
    IOptions<ProcessingOptions> processing) : ITrackFiles
{
    private IProcessingStorage Cloud => services.GetRequiredService<IProcessingStorage>();
    private bool Local => options.Value.Mode == StorageMode.Local;
    public bool Enabled => options.Value.Mode != StorageMode.Disabled;
    public bool Accepts => Enabled && processing.Value.Mode != ProcessingMode.Disabled;
    internal static string Key(Guid id, string name) => $"audio/{id:N}/{name}";
    public string FilePath(Guid id, string name) =>
        Path.Combine(services.GetRequiredService<StoragePaths>().Root, Key(id, name));

    public async Task<TrackSave> SaveUploadAsync(Guid id, Stream upload, long maxBytes, CancellationToken ct)
    {
        await using var body = new UploadBodyStream(upload, maxBytes);
        try
        {
            if (!await body.HasContentAsync(ct)) return TrackSave.Empty;
            if (Local) await CopyLocalAsync(id, "source", body, ct);
            else await Cloud.UploadAsync(Cloud.UploadBucket, Key(id, "source"), body, "application/octet-stream", ct);
            return TrackSave.Saved;
        }
        catch (UploadTooLargeException) { return TrackSave.TooLarge; }
    }

    public async Task SaveTrackAsync(Guid id, byte[] mp3, CancellationToken ct)
    {
        using var input = new MemoryStream(mp3, writable: false);
        if (Local) await CopyLocalAsync(id, "stream.mp3", input, ct);
        else await Cloud.UploadAsync(Cloud.ReleaseBucket, Key(id, "stream.mp3"), input, "audio/mpeg", ct);
    }

    private async Task CopyLocalAsync(Guid id, string name, Stream input, CancellationToken ct)
    {
        var path = FilePath(id, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            await using var file = File.Create(path);
            await input.CopyToAsync(file, ct);
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    public async Task<byte[]?> CutAsync(Guid id, long bytes, int startSeconds, int durationSeconds, CancellationToken ct)
    {
        var (offset, count) = AudioArtifact.CutRange(bytes, startSeconds, durationSeconds);
        if (count <= 0) return null;
        var part = new byte[count];
        await ReadAsync(id, part, offset, count, ct);
        return AudioArtifact.Cut(part, durationSeconds);
    }

    public Task<string> SignInputAsync(Guid id, CancellationToken ct) =>
        Cloud.SignReadAsync(Cloud.UploadBucket, Key(id, "source"), TimeSpan.FromMinutes(20), ct);
    public Task<string> SignOutputAsync(Guid id, CancellationToken ct) =>
        Cloud.SignWriteAsync(Cloud.UploadBucket, Key(id, "processed"), TimeSpan.FromMinutes(20), ct);

    public Task DownloadOutputAsync(Guid id, Stream destination, CancellationToken ct) =>
        Cloud.DownloadAsync(Cloud.UploadBucket, Key(id, "processed"), destination, ct);

    private static void DeleteLocal(string path)
    {
        // An empty or interrupted upload may never have created the asset directory.
        var directory = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(directory)) return;
        try
        {
            File.Delete(path);
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
        catch (DirectoryNotFoundException) { /* Already cleaned up by another worker. */ }
    }

    public async Task DeleteTemporaryAsync(Guid id, CancellationToken ct)
    {
        if (Local) DeleteLocal(FilePath(id, "source"));
        else
        {
            await Cloud.DeleteAsync(Cloud.UploadBucket, Key(id, "source"), ct);
            await Cloud.DeleteAsync(Cloud.UploadBucket, Key(id, "processed"), ct);
        }
    }

    public async Task DeleteTrackAsync(Guid id, CancellationToken ct)
    {
        if (Local) DeleteLocal(FilePath(id, "stream.mp3"));
        else await Cloud.DeleteAsync(Cloud.ReleaseBucket, Key(id, "stream.mp3"), ct);
    }

    public async Task ReadAsync(Guid id, byte[] buffer, long offset, int count, CancellationToken ct)
    {
        if (Local)
        {
            await using var file = File.OpenRead(FilePath(id, "stream.mp3"));
            file.Position = offset;
            await file.ReadExactlyAsync(buffer.AsMemory(0, count), ct);
            return;
        }
        using var stream = new MemoryStream(buffer, 0, count, writable: true);
        await Cloud.DownloadAsync(Cloud.ReleaseBucket, Key(id, "stream.mp3"), stream, ct, offset, offset + count - 1);
        if (stream.Position != count) throw new EndOfStreamException("Incomplete audio range.");
    }
}
