using System.Formats.Tar;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Format;

namespace Ayrport.Processor;

/// <summary>
/// Checks one <c>.ayr</c> file and unpacks the files of its work. Run only in an isolated process with no application
/// credentials: a stranger made the file.
/// </summary>
public static class WorkPackageProcessor
{
    /// <summary>
    /// Writes a TAR: the files of the work under <see cref="PackageRejection.Files"/>, in the order of the file, or its
    /// <see cref="PackageRejection"/> alone. Throws only for I/O and other processing failures.
    /// </summary>
    /// <param name="tar">Empty, with a position that can be set.</param>
    /// <param name="scratch">A folder that has room for the largest file.</param>
    public static async Task<PackageRejection?> ProcessAsync(Stream file, Stream tar, string scratch, CancellationToken ct = default)
    {
        try
        {
            await UnpackAsync(file, tar, scratch, ct);
            return null;
        }
        catch (Exception error) when (PackageRejection.Of(error) is { } rejection)
        {
            await RejectAsync(rejection, tar, ct);
            return rejection;
        }
    }

    /// <summary>A TAR with nothing but the rejection, whatever was written before.</summary>
    public static async Task RejectAsync(PackageRejection rejection, Stream tar, CancellationToken ct)
    {
        tar.SetLength(0);
        await using var writer = new TarWriter(tar, leaveOpen: true);
        using var content = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(rejection, JsonSerializerOptions.Web));
        await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, PackageRejection.FileName) { DataStream = content }, ct);
    }

    private static async Task UnpackAsync(Stream file, Stream tar, string scratch, CancellationToken ct)
    {
        var work = await AyrFile.OpenAsync(file, ct: ct);
        foreach (var entry in work.Entries)
            if (entry.Type is not null && PackagePath.IsPrivate(entry.Name))
                throw new PackageRejectedException(PackageRejections.PrivateFile, "A file has a private name.", entry.Name);

        var unpacked = Path.Combine(scratch, "entry");
        await using var writer = new TarWriter(tar, leaveOpen: true);
        foreach (var entry in work.Entries.Where(entry => entry.Type is not null))
        {
            await using var content = new FileStream(unpacked, FileMode.Create, FileAccess.ReadWrite, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            await work.CopyAsync(entry, content, ct);
            content.Position = 0;
            await writer.WriteEntryAsync(
                new PaxTarEntry(TarEntryType.RegularFile, PackageRejection.Files + entry.Name) { DataStream = content }, ct);
        }
        // The rest: the source part, which goes only to the people who edit the title.
        await work.CompareAllAsync(ct);
    }
}
