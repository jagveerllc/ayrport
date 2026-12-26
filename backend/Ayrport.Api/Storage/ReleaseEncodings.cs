using System.IO.Compression;
using Ayrport.Application.Publishing;

namespace Ayrport.Api.Storage;

/// <summary>
/// Brotli copies of a release's files, made by trusted code after the processor's output is verified, so nothing a
/// publisher sent is ever decoded here: the copies are only ever compressed from verified bytes. Delivery sends a
/// copy (<c>Content-Encoding: br</c>) to browsers that accept it and counts the bytes it sends. A copy is kept only
/// when it saves at least a tenth of the file; already-compressed formats and small files are left alone. Copies
/// are a serving optimisation: they don't count against <c>retained_bytes_mb</c>, and a release without them (or with
/// one missing) is served as stored.
/// </summary>
public static class ReleaseEncodings
{
    /// <summary>The content coding the copies use.</summary>
    public const string Brotli = "br";

    /// <summary>Files below this aren't worth a copy (and its request header bytes).</summary>
    public const long MinBytes = 1024;

    /// <summary>
    /// Brotli quality 11 for files up to <see cref="SmallFileBytes"/>, while a release has spent less than
    /// <see cref="MaxBestQualityBytes"/> on it; quality 5 otherwise. Measured on a 40 MB executable, 5 is within 2% of
    /// 9's size at four times its speed (about 40 MB/s), and 11 is 15% smaller but ninety times slower, so it is kept
    /// for scripts and pages, where it matters most and costs little.
    /// </summary>
    public const int FastQuality = 5;

    public const int BestQuality = 11;
    public const long SmallFileBytes = 1024 * 1024;
    public const long MaxBestQualityBytes = 8L * 1024 * 1024;

    /// <summary>The default window (4 MiB), which every browser's decoder accepts.</summary>
    public const int Window = 22;

    private static readonly HashSet<string> Compressed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".avif", ".jxl", ".ico",
        ".mp3", ".ogg", ".oga", ".opus", ".m4a", ".aac", ".flac", ".mp4", ".m4v", ".webm", ".ogv", ".mov",
        ".zip", ".gz", ".br", ".zst", ".xz", ".bz2", ".7z", ".rar", ".woff", ".woff2", ".ktx2", ".basis"
    };

    /// <summary>The file might be worth a copy: big enough, and not in a format that is compressed already.</summary>
    public static bool IsCandidate(string path, long bytes) =>
        bytes >= MinBytes && !Compressed.Contains(Path.GetExtension(path));

    /// <summary>Where local storage keeps a release's copy of <paramref name="path"/>.</summary>
    public static string LocalPath(StoragePaths paths, Guid releaseId, string path) =>
        Path.Combine(paths.Encoded(releaseId), Brotli, path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Where a bucket keeps a release's copy of <paramref name="path"/>.</summary>
    public static string ObjectKey(Guid releaseId, string path) => $"encoded/{releaseId:N}/{Brotli}/{path}";

    /// <summary>
    /// Compresses each candidate among <paramref name="files"/> from <paramref name="sourceRoot"/> into a temporary
    /// file and hands it to <paramref name="keep"/> when it saved enough. Returns the copies' sizes by path.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, long>> EncodeAsync(string sourceRoot,
        IReadOnlyList<ProcessedFile> files, string scratch,
        Func<ProcessedFile, string, CancellationToken, Task> keep, CancellationToken ct)
    {
        var plan = Plan(files);
        var sizes = new System.Collections.Concurrent.ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        Directory.CreateDirectory(scratch);
        try
        {
            await Parallel.ForEachAsync(plan,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 4),
                    CancellationToken = ct },
                async (item, token) =>
                {
                    var (file, quality) = item;
                    var source = Path.Combine(sourceRoot, file.Path.Replace('/', Path.DirectorySeparatorChar));
                    var temporary = Path.Combine(scratch, Guid.NewGuid().ToString("N"));
                    try
                    {
                        long written;
                        await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read,
                            FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                        await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                            FileShare.None, 64 * 1024, FileOptions.Asynchronous))
                        {
                            await CompressAsync(input, output, quality, token);
                            written = output.Length;
                        }
                        if (!IsWorthKeeping(file.Bytes, written)) return;
                        await keep(file, temporary, token);
                        sizes[file.Path] = written;
                    }
                    finally
                    {
                        File.Delete(temporary);
                    }
                });
        }
        finally
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        return sizes;
    }

    /// <summary>A copy is kept when it is at most nine tenths of the file.</summary>
    public static bool IsWorthKeeping(long bytes, long encodedBytes) => encodedBytes * 10 <= bytes * 9;

    /// <summary>The candidates in inventory order, each with its quality.</summary>
    public static IReadOnlyList<(ProcessedFile File, int Quality)> Plan(IReadOnlyList<ProcessedFile> files)
    {
        var plan = new List<(ProcessedFile, int)>();
        long best = 0;
        foreach (var file in files)
        {
            if (!IsCandidate(file.Path, file.Bytes)) continue;
            var quality = FastQuality;
            if (file.Bytes <= SmallFileBytes && best + file.Bytes <= MaxBestQualityBytes)
            {
                quality = BestQuality;
                best += file.Bytes;
            }
            plan.Add((file, quality));
        }
        return plan;
    }

    public static async Task CompressAsync(Stream input, Stream output, int quality, CancellationToken ct)
    {
        using var encoder = new BrotliEncoder(quality, Window);
        var source = new byte[128 * 1024];
        var target = new byte[BrotliEncoder.GetMaxCompressedLength(source.Length)];
        while (true)
        {
            var read = await input.ReadAsync(source, ct);
            var final = read == 0;
            var remaining = source.AsMemory(0, read);
            while (true)
            {
                var status = encoder.Compress(remaining.Span, target, out var consumed, out var written, final);
                if (written > 0) await output.WriteAsync(target.AsMemory(0, written), ct);
                remaining = remaining[consumed..];
                if (status == System.Buffers.OperationStatus.InvalidData)
                    throw new InvalidDataException("Brotli compression failed.");
                if (status == System.Buffers.OperationStatus.Done) break;
                if (status == System.Buffers.OperationStatus.NeedMoreData && !final) break;
                // DestinationTooSmall: write what fits and continue with the rest.
            }
            if (final) break;
        }
    }
}
