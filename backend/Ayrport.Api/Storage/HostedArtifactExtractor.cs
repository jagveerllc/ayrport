using System.Formats.Tar;
using Ayrport.Application.Publishing;

namespace Ayrport.Api.Storage;

/// <summary>Extracts the isolated Job's flat TAR into a fresh private directory.</summary>
public static class HostedArtifactExtractor
{
    /// <exception cref="InvalidDataException">The TAR is malformed, truncated or not what a processor writes.</exception>
    public static async Task ExtractAsync(string tarPath, string target, CancellationToken ct = default)
    {
        try { await ExtractEntriesAsync(tarPath, target, ct); }
        catch (Exception error) when (IsMalformedTar(error))
        {
            throw new InvalidDataException("The processor output TAR is malformed.", error);
        }
    }

    /// <summary>
    /// How <see cref="TarReader"/> reports bytes that aren't a well-formed TAR. The output comes from untrusted code, so
    /// this is a rejected package (and a finished Job), never a transient failure retried forever.
    /// </summary>
    public static bool IsMalformedTar(Exception error) =>
        error is EndOfStreamException or FormatException or ArgumentException;

    private static async Task ExtractEntriesAsync(string tarPath, string target, CancellationToken ct)
    {
        await using var source = File.OpenRead(tarPath);
        using var tar = new TarReader(source);
        var count = 0;
        long total = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await tar.GetNextEntryAsync(cancellationToken: ct) is { } entry)
        {
            if (++count > WorkPackageInspector.MaxFiles + 1 ||
                entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                !PackagePath.IsSafe(entry.Name) || folders.Contains(entry.Name) || !names.Add(entry.Name) ||
                entry.DataStream is null || entry.Length < 0 ||
                entry.Length > WorkPackageInspector.MaxExpandedBytes + ProcessedOutputVerifier.MaxInventoryBytes - total)
                throw new InvalidDataException("The processor output TAR is invalid.");
            for (var i = entry.Name.IndexOf('/'); i >= 0; i = entry.Name.IndexOf('/', i + 1))
            {
                var folder = entry.Name[..i];
                if (names.Contains(folder))
                    throw new InvalidDataException("The processor output contains a file as a parent directory.");
                folders.Add(folder);
            }
            total += entry.Length;
            var path = Path.Combine(target, entry.Name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 64 * 1024, FileOptions.Asynchronous);
            await entry.DataStream.CopyToAsync(output, ct);
            if (output.Length != entry.Length)
                throw new InvalidDataException("The processor output TAR has a truncated file.");
        }
    }
}
