using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Processor;

/// <summary>A processed package, or the code it was refused with.</summary>
public sealed record PackageProcessingResult(ProcessedPackage? Package, string? RejectionCode);

/// <summary>One-shot bounded extraction. Run only in an isolated process with no application credentials.</summary>
public static class GamePackageProcessor
{
    /// <summary>
    /// Writes <paramref name="outputDirectory"/> (which must not exist): the release's files and their inventory, or,
    /// when the package is refused, its <see cref="PackageRejection"/> alone. Throws only for I/O and other processing
    /// failures.
    /// </summary>
    public static async Task<PackageProcessingResult> ProcessOrRejectAsync(string archivePath,
        string outputDirectory, CancellationToken ct = default)
    {
        try
        {
            return new(await ProcessAsync(archivePath, outputDirectory, ct), null);
        }
        catch (PackageRejectedException rejected)
        {
            // ProcessAsync removed whatever it had written.
            await WriteRejectionAsync(outputDirectory, rejected.Code, ct);
            return new(null, rejected.Code);
        }
    }

    /// <summary>A new directory holding only the rejection's descriptor.</summary>
    public static async Task WriteRejectionAsync(string outputDirectory, string code, CancellationToken ct)
    {
        Directory.CreateDirectory(outputDirectory);
        await File.WriteAllTextAsync(Path.Combine(outputDirectory, PackageRejection.FileName),
            JsonSerializer.Serialize(new PackageRejection(code), ProcessedOutputVerifier.Json), ct);
    }

    /// <exception cref="PackageRejectedException">The package is refused; nothing is left in the output.</exception>
    public static async Task<ProcessedPackage> ProcessAsync(
        string archivePath, string outputDirectory, CancellationToken ct = default)
    {
        if (Directory.Exists(outputDirectory) || File.Exists(outputDirectory))
            throw new IOException("The output directory already exists.");

        await using var input = File.OpenRead(archivePath);
        var inspection = GamePackageInspector.Inspect(input);
        input.Position = 0;
        var archiveHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(input, ct));
        input.Position = 0;

        var root = Path.GetFullPath(outputDirectory) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(outputDirectory);
        var results = new List<ProcessedFile>(inspection.Files.Count);
        try
        {
            using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                // Folders, macOS's resource forks and anything outside the package's root folder aren't the game's.
                if (entry.FullName.EndsWith('/') ||
                    entry.FullName.StartsWith(GamePackageInspector.MacMetadataFolder, StringComparison.Ordinal) ||
                    !entry.FullName.StartsWith(inspection.Root, StringComparison.Ordinal))
                    continue;
                var path = entry.FullName[inspection.Root.Length..];
                var destination = Path.GetFullPath(Path.Combine(outputDirectory,
                    path.Replace('/', Path.DirectorySeparatorChar)));
                if (!destination.StartsWith(root, StringComparison.Ordinal))
                    throw new PackageRejectedException(PackageRejections.UnsafePath,
                        "The package contains a path outside its release directory.");
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 64 * 1024, FileOptions.Asynchronous);
                await using var source = GamePackageInspector.OpenEntry(entry);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[64 * 1024];
                long written = 0;
                while (true)
                {
                    var count = await source.ReadAsync(buffer, ct);
                    if (count == 0) break;
                    written += count;
                    if (written > entry.Length || written > GamePackageInspector.MaxExpandedBytes)
                        throw Damaged("An entry exceeded its declared size.");
                    await target.WriteAsync(buffer.AsMemory(0, count), ct);
                    hash.AppendData(buffer, 0, count);
                }
                if (written != entry.Length)
                    throw Damaged("An entry did not match its declared size.");
                results.Add(new(path, written, Convert.ToHexStringLower(hash.GetHashAndReset())));
            }
            // A version 3 release pins all dependencies, including its SDK, in the submitted archive.
            if (inspection.Declarations.Artifact is null &&
                await GameSdk.AddAsync(outputDirectory, inspection.EntryPoint, results, ct) is { } sdk)
                results.Add(sdk);
            var package = new ProcessedPackage(inspection.EntryPoint, archiveHash, results,
                results.Sum(f => f.Bytes)) { Declarations = inspection.Declarations };
            await File.WriteAllTextAsync(Path.Combine(outputDirectory, "release-inventory.json"),
                JsonSerializer.Serialize(package), ct);
            return package;
        }
        catch (InvalidDataException error)
        {
            // A damaged entry (a bad checksum or compressed stream) is an unreadable ZIP.
            Directory.Delete(outputDirectory, recursive: true);
            throw Damaged(error.Message);
        }
        catch
        {
            Directory.Delete(outputDirectory, recursive: true);
            throw;
        }
    }

    private static PackageRejectedException Damaged(string message) => new(PackageRejections.NotZip, message);
}
