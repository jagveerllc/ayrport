using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Ayrport.Api.Storage;
using Ayrport.Application.Delivery;
using Google;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Delivery;

/// <summary>
/// Only the authorised work-file path may seed an operator pin. Its durable object contains just
/// the verified bytes, independent of any release. Replicas verify both the digest and the
/// server-generated Brotli representation before serving them. No publisher-supplied compression.
/// </summary>
public sealed class SharedLibraryStore(IOptions<StorageOptions> storage, IServiceProvider services,
    ILogger<SharedLibraryStore> logger) : IDisposable
{
    public const int MaxBytes = 64 * 1024 * 1024;
    private const int CacheBytes = 2 * MaxBytes;
    private sealed record Library(byte[] Raw, byte[]? Brotli)
    {
        public int Size => Raw.Length + (Brotli?.Length ?? 0);
    }

    // Bound the cost of cold loads across all pins. Hot requests open independent streams over
    // immutable data, so neither a slow download nor eviction holds up other players.
    private readonly SemaphoreSlim fill = new(1, 1);
    private readonly ConcurrentDictionary<string, Library> ready = new();
    private readonly Queue<string> insertionOrder = new();
    private int residentBytes;

    internal static string Key(string sha256) => $"shared/sha256/{sha256}";

    public async Task<bool> EnsureAsync(WorkFileGrant source, CancellationToken ct) =>
        source.File.Bytes is > 0 and <= MaxBytes &&
        await GetAsync(source.File.Sha256, source, ct) is { } data && data.Raw.Length == source.File.Bytes;

    /// <summary>Whether it is here already, for a file that may not fill the store: nobody has checked a draft.</summary>
    public async Task<bool> HasAsync(string sha256, CancellationToken ct) => await GetAsync(sha256, null, ct) is not null;

    public async Task<(Stream? Content, bool Encoded)> OpenAsync(string sha256, bool acceptsBrotli,
        CancellationToken ct)
    {
        var data = await GetAsync(sha256, null, ct);
        if (data is null) return (null, false);
        if (acceptsBrotli && data.Brotli is { } encoded)
            return (new MemoryStream(encoded, writable: false), true);
        return (new MemoryStream(data.Raw, writable: false), false);
    }

    private async Task<Library?> GetAsync(string sha256, WorkFileGrant? source, CancellationToken ct)
    {
        if (ready.TryGetValue(sha256, out var data)) return data;
        if (storage.Value.Mode == StorageMode.Disabled ||
            sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigitLower)) return null;

        await fill.WaitAsync(ct);
        try
        {
            if (ready.TryGetValue(sha256, out data)) return data;
            var key = Key(sha256);
            var bytes = await ReadAsync(key, ct);
            var publish = bytes is null;
            if (publish)
            {
                // Never cache misses: another replica may be publishing this digest now.
                if (source is null) return null;
                bytes = await ReadAsync(GcsWorkStorage.ReleaseKey(source.ReleaseId, source.Path), ct);
                if (bytes is null || bytes.Length != source.File.Bytes) return null;
            }

            if (bytes is not { Length: > 0 } || Convert.ToHexStringLower(SHA256.HashData(bytes)) != sha256)
                throw new InvalidDataException("Shared library bytes do not match the configured digest.");
            if (publish) await PublishAsync(key, bytes, ct);

            data = new Library(bytes, await EncodedAsync(bytes, key + ".br", publish ? source : null, ct));
            while (residentBytes + data.Size > CacheBytes)
            {
                if (ready.TryRemove(insertionOrder.Dequeue(), out var evicted))
                    residentBytes -= evicted.Size;
            }
            insertionOrder.Enqueue(sha256);
            residentBytes += data.Size;
            ready[sha256] = data;
            return data;
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Shared library {Digest} is unavailable.", sha256);
            return null;
        }
        finally { fill.Release(); }
    }

    // Only read compressed bytes from private namespaces written by ReleaseEncodings or by this
    // store, never a .br file in the package. A missing or corrupt copy cannot prevent raw delivery.
    private async Task<byte[]?> EncodedAsync(byte[] raw, string key, WorkFileGrant? source, CancellationToken ct)
    {
        if (raw.Length < ReleaseEncodings.MinBytes) return null;
        byte[]? encoded = null;
        try
        {
            if (source is null)
                encoded = await ReadAsync(key, ct);
            else if (source.File.BrotliBytes is > 0 and <= MaxBytes)
                encoded = await ReadAsync(ReleaseEncodings.ObjectKey(source.ReleaseId, source.Path), ct);

            if (encoded is not null && (source is null || encoded.Length == source.File.BrotliBytes) &&
                ReleaseEncodings.IsWorthKeeping(raw.Length, encoded.Length) && Matches(encoded, raw))
            {
                if (source is null) return encoded;
            }
            else
            {
                using var input = new MemoryStream(raw, writable: false);
                await using var output = Scratch();
                await ReleaseEncodings.CompressAsync(input, output, ReleaseEncodings.FastQuality, ct);
                if (!ReleaseEncodings.IsWorthKeeping(raw.Length, output.Length)) return null;
                output.Position = 0;
                encoded = await ReadBoundedAsync(output, ct);
            }
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not prepare optional shared Brotli copy {Key}.", key);
            return null;
        }
        try { await PublishAsync(key, encoded, ct); }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not persist optional shared Brotli copy {Key}.", key);
        }
        return encoded;
    }

    private static bool Matches(ReadOnlySpan<byte> encoded, ReadOnlySpan<byte> raw)
    {
        using var decoder = new BrotliDecoder();
        Span<byte> block = stackalloc byte[16384];
        while (true)
        {
            var status = decoder.Decompress(encoded, block, out var consumed, out var written);
            if (!raw.StartsWith(block[..written])) return false;
            raw = raw[written..];
            encoded = encoded[consumed..];
            if (status == OperationStatus.Done) return raw.IsEmpty && encoded.IsEmpty;
            if (status != OperationStatus.DestinationTooSmall || written == 0) return false;
        }
    }

    private async Task<byte[]?> ReadAsync(string key, CancellationToken ct)
    {
        try
        {
            if (storage.Value.Mode == StorageMode.Local)
            {
                await using var local = File.OpenRead(LocalPath(key));
                return await ReadBoundedAsync(local, ct);
            }

            var bucket = services.GetRequiredService<IProcessingStorage>();
            // Download into bounded scratch rather than allocating 64 MiB for every cold lookup.
            await using var scratch = Scratch();
            await using var destination = new BoundedFileWriteStream(scratch, MaxBytes);
            await bucket.DownloadAsync(bucket.ReleaseBucket, key, destination, ct);
            scratch.Position = 0;
            return await ReadBoundedAsync(scratch, ct);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (GoogleApiException error) when (error.HttpStatusCode == HttpStatusCode.NotFound) { return null; }
    }

    private static async Task<byte[]> ReadBoundedAsync(FileStream file, CancellationToken ct)
    {
        var length = file.Length;
        if (length > MaxBytes) throw new InvalidDataException("Shared library is too large.");
        var bytes = new byte[length];
        await file.ReadExactlyAsync(bytes, ct);
        return bytes;
    }

    private async Task PublishAsync(string key, byte[] bytes, CancellationToken ct)
    {
        // Simultaneous writers can only publish identical bytes. Both storage backends make the
        // object visible in one operation, so another replica can never read a partial library.
        if (storage.Value.Mode == StorageMode.Gcs)
        {
            var bucket = services.GetRequiredService<IProcessingStorage>();
            using var content = new MemoryStream(bytes, writable: false);
            await bucket.UploadAsync(bucket.ReleaseBucket, key, content, "application/octet-stream", ct);
            return;
        }

        var path = LocalPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var staging = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllBytesAsync(staging, bytes, ct);
            File.Move(staging, path, overwrite: true);
        }
        finally { File.Delete(staging); }
    }

    private string LocalPath(string key) => Path.Combine(services.GetRequiredService<StoragePaths>().Root, key);

    private static FileStream Scratch() => new(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
        FileOptions.Asynchronous | FileOptions.DeleteOnClose);

    public void Dispose() => fill.Dispose();
}
