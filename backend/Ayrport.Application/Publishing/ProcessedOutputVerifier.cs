using System.Security.Cryptography;
using System.Text.Json;

namespace Ayrport.Application.Publishing;

/// <summary>Trusted orchestration checks every processor output before it becomes a release.</summary>
public static class ProcessedOutputVerifier
{
    private const long MaxRejectionBytes = 4 * 1024;

    /// <summary>
    /// More than the largest inventory the processor can write: every file at the longest path, each of its
    /// characters escaped (<c>\uXXXX</c>, six bytes), with room for its size, digest and property names.
    /// </summary>
    public const long MaxInventoryBytes = WorkPackageInspector.MaxFiles * (PackagePath.MaxLength * 6L + 256);

    /// <summary>
    /// The release the processor wrote, checked file by file against its inventory and the package contract.
    /// </summary>
    /// <exception cref="PackageRejectedException">
    /// The processor refused the package: its output is only a <see cref="PackageRejection"/>, whose code is accepted
    /// only when it is a known one (<see cref="PackageRejections.Accept"/>).
    /// </exception>
    /// <exception cref="InvalidDataException">The output is malformed or doesn't match its inventory.</exception>
    public static async Task<ProcessedPackage> VerifyAsync(
        string outputDirectory, string expectedArchiveSha256, CancellationToken ct = default)
    {
        await ThrowIfRejectedAsync(outputDirectory, ct);
        var inventoryPath = Path.Combine(outputDirectory, "release-inventory.json");
        if (!File.Exists(inventoryPath) || File.GetAttributes(inventoryPath).HasFlag(FileAttributes.ReparsePoint) ||
            new FileInfo(inventoryPath).Length > MaxInventoryBytes)
            throw new InvalidDataException("The processor inventory is missing or too large.");
        ProcessedPackage? package;
        try
        {
            await using var stream = File.OpenRead(inventoryPath);
            package = await JsonSerializer.DeserializeAsync<ProcessedPackage>(stream, cancellationToken: ct);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The processor inventory is malformed.", error);
        }
        if (package?.Files is null || package.Files.Any(file => file?.Path is null || file.Sha256 is null) ||
            package.EntryPoint != "index.html" ||
            !string.Equals(package.ArchiveSha256, expectedArchiveSha256, StringComparison.Ordinal) ||
            package.Files.Count is < 1 or > WorkPackageInspector.MaxFiles ||
            package.TotalBytes is < 0 or > WorkPackageInspector.MaxExpandedBytes)
            throw new InvalidDataException("The processor inventory is invalid.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        var root = Path.GetFullPath(outputDirectory) + Path.DirectorySeparatorChar;
        foreach (var file in package.Files)
        {
            if (!PackagePath.IsSafe(file.Path) || !names.Add(file.Path) ||
                file.Bytes < 0 || file.Bytes > WorkPackageInspector.MaxExpandedBytes - total ||
                file.Sha256.Length != 64 || !file.Sha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
                throw new InvalidDataException("The processor inventory has an invalid file.");
            WorkPackageManifest.CheckEntrySize(file.Path, file.Bytes);
            var path = Path.GetFullPath(Path.Combine(outputDirectory,
                file.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(root, StringComparison.Ordinal) || !File.Exists(path) ||
                HasLinkInPath(outputDirectory, file.Path) ||
                new FileInfo(path).Length != file.Bytes)
                throw new InvalidDataException("The processor output does not match its inventory.");
            await using var input = File.OpenRead(path);
            var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(input, ct));
            if (!string.Equals(digest, file.Sha256, StringComparison.Ordinal))
                throw new InvalidDataException("The processor output digest changed.");
            total += file.Bytes;
        }
        if (total != package.TotalBytes || !names.Contains(WorkPackageManifest.EntryPoint))
            throw new InvalidDataException("The processor output is incomplete.");

        var actualFiles = EnumerateSafeFiles(outputDirectory)
            .Select(path => Path.GetRelativePath(outputDirectory, path)
                .Replace(Path.DirectorySeparatorChar, '/'))
            .Where(path => path != "release-inventory.json")
            .ToHashSet(StringComparer.Ordinal);
        var paths = package.Files.Select(file => file.Path).ToArray();
        if (!actualFiles.SetEquals(paths))
            throw new InvalidDataException("The processor output contains unexpected files.");
        if (WorkPackageInspector.ReservedPath(paths) is not null)
            throw new InvalidDataException("The processor output has a reserved path.");
        // Require the exact root manifest name, as at ZIP intake.
        if (!names.Contains(WorkPackageManifest.FileName))
            package = package with { Declarations = WorkPackageManifest.Parse(null, paths) };
        else
        {
            var manifestPath = Path.Combine(outputDirectory, WorkPackageManifest.FileName);
            if (!paths.Contains(WorkPackageManifest.FileName, StringComparer.Ordinal) ||
                new FileInfo(manifestPath).Length > WorkPackageInspector.MaxManifestBytes)
                throw new InvalidDataException("The game manifest is too large or misnamed.");
            await using var manifest = File.OpenRead(manifestPath);
            package = package with { Declarations = WorkPackageManifest.Parse(manifest, paths) };
        }
        return package;
    }

    /// <summary>A rejection comes alone; its code reaches the publisher only when it is a known one.</summary>
    private static async Task ThrowIfRejectedAsync(string outputDirectory, CancellationToken ct)
    {
        var path = Path.Combine(outputDirectory, PackageRejection.FileName);
        if (!File.Exists(path) || Directory.EnumerateFileSystemEntries(outputDirectory).Skip(1).Any())
            return;
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
            new FileInfo(path).Length > MaxRejectionBytes)
            throw new InvalidDataException("The processor's rejection is malformed.");
        PackageRejection? rejection;
        try
        {
            await using var stream = File.OpenRead(path);
            rejection = await JsonSerializer.DeserializeAsync<PackageRejection>(stream, Json, ct);
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The processor's rejection is malformed.");
        }
        var code = PackageRejections.Accept(rejection?.Code);
        throw new PackageRejectedException(code, "The processor refused the package: " + code, rejection?.File);
    }

    /// <summary>How the processor writes, and the trusted side reads, its descriptors.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);

    private static bool HasLinkInPath(string root, string relative)
    {
        var current = Path.GetFullPath(root);
        foreach (var segment in relative.Split('/'))
        {
            current = Path.Combine(current, segment);
            if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                return true;
        }
        return false;
    }

    private static IEnumerable<string> EnumerateSafeFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("The processor output contains a link.");
                if (attributes.HasFlag(FileAttributes.Directory)) pending.Push(path);
                else yield return path;
            }
        }
    }
}
