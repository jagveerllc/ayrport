using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Format;

namespace Ayrport.Api.Storage;

/// <summary>A version that passed every check, and the files that it is stored from.</summary>
/// <param name="Package">Where the file is that people download.</param>
/// <param name="Source">Where the uploaded file is, when it is kept for its source part.</param>
public sealed record TakenWork(CheckedWork Work, string Package, string? Source);

/// <summary>
/// Takes what the isolated check made of an <c>.ayr</c> file (docs/contracts.md, "Isolated processing"). The check handles a
/// stranger's file, so nothing that it says is believed: the uploaded file's own contents list, which is never compressed, says
/// which files there are, and each one has to have exactly the bytes that the list promises. Nothing is unpacked here.
/// </summary>
public static class ProcessorOutput
{
    /// <summary>All files of the largest work, with what a TAR puts around them.</summary>
    public const long MaxBytes = 600L * 1024 * 1024;

    private const int MaxRejectionBytes = 4096;

    /// <param name="original">The file as it was uploaded.</param>
    /// <param name="sha256">What was stored of it then.</param>
    /// <param name="target">A directory that is empty or not there yet. The files of the work are in it afterwards.</param>
    /// <param name="package">Where to write the package, when it isn't the original.</param>
    /// <exception cref="PackageRejectedException">The file was refused, for a reason that its maker can do something about.</exception>
    /// <exception cref="InvalidDataException">The output isn't what a processor writes for this file.</exception>
    public static async Task<TakenWork> TakeAsync(string tar, string original, string sha256, string target, string package,
        CancellationToken ct = default)
    {
        await using var file = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
        if (Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct)) != sha256)
            throw new InvalidDataException("The uploaded file changed.");
        try
        {
            await using var output = new FileStream(tar, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var reader = new TarReader(output);
            var first = await NextAsync(reader, ct);
            if (first?.Name == PackageRejection.FileName) throw (await RejectionAsync(first, ct)).Accept();

            AyrFile work;
            try { work = await AyrFile.OpenPackedAsync(file, ct: ct); }
            catch (AyrException error) { throw PackageRejection.Of(error)!.Accept(); }
            await UnpackAsync(work, reader, first, target, ct);

            var changed = work.Entries.Any(entry => entry.Type is null);
            if (changed)
                await using (var made = new FileStream(package, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.Asynchronous))
                    await AyrPack.WriteWithoutSourceAsync(work, file, made, ct);
            var source = work.Entries.Any(entry => entry.Name.StartsWith("source/", StringComparison.Ordinal));
            return new(new(WorkContents.Keep(work.Contents), work.Fingerprint, sha256, [.. Files(work.Contents)],
                new FileInfo(changed ? package : original).Length, source ? file.Length : 0), changed ? package : original, source ? original : null);
        }
        catch (Exception error) when (IsMalformedTar(error))
        {
            throw new InvalidDataException("The processor output TAR is malformed.", error);
        }
    }

    /// <summary>
    /// How <see cref="TarReader"/> reports bytes that aren't a well-formed TAR. The output comes from untrusted code, so
    /// this is a rejected file (and a finished Job), never a transient failure retried forever.
    /// </summary>
    public static bool IsMalformedTar(Exception error) => error is EndOfStreamException or FormatException or ArgumentException;

    private static async Task<TarEntry?> NextAsync(TarReader reader, CancellationToken ct)
    {
        if (await reader.GetNextEntryAsync(cancellationToken: ct) is not { } entry) return null;
        return entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile
            ? entry : throw new InvalidDataException("The processor output has something else than files.");
    }

    private static async Task<PackageRejection> RejectionAsync(TarEntry entry, CancellationToken ct)
    {
        if (entry.DataStream is null || entry.Length > MaxRejectionBytes) throw new InvalidDataException("The processor's refusal is too long.");
        try
        {
            return await JsonSerializer.DeserializeAsync<PackageRejection>(entry.DataStream, JsonSerializerOptions.Web, ct)
                ?? throw new InvalidDataException("The processor's refusal is empty.");
        }
        catch (JsonException error) { throw new InvalidDataException("The processor's refusal can't be read.", error); }
    }

    private static async Task UnpackAsync(AyrFile work, TarReader reader, TarEntry? entry, string target, CancellationToken ct)
    {
        var expected = work.Entries.Where(file => file.Type is not null).ToDictionary(file => PackageRejection.Files + file.Name, StringComparer.Ordinal);
        for (; entry is not null; entry = await NextAsync(reader, ct))
        {
            if (!expected.Remove(entry.Name, out var file) || entry.Length != file.Size)
                throw new InvalidDataException("The processor output has a file that isn't in the contents list.");
            var path = Path.Combine(target, file.Name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
            using var sha256 = SHA256.Create();
            await using (var hashed = new CryptoStream(output, sha256, CryptoStreamMode.Write, leaveOpen: true))
                await (entry.DataStream ?? Stream.Null).CopyToAsync(hashed, ct);
            if (output.Length != file.Size || Convert.ToHexStringLower(sha256.Hash!) != file.Sha256)
                throw new InvalidDataException("The processor output has a file with other content than the contents list says.");
        }
        if (expected.Count > 0) throw new InvalidDataException("The processor output lacks a file.");
    }

    private static IEnumerable<ReleaseFile> Files(JsonElement contents) =>
        contents.GetProperty("files").EnumerateArray().Select(file => new ReleaseFile(file.GetProperty("path").GetString()!,
            file.GetProperty("size").GetInt64(), file.GetProperty("sha256").GetString()!, file.GetProperty("type").GetString()!,
            file.TryGetProperty("license", out var license) && license.TryGetProperty("spdx", out var spdx) &&
                OpenLicenses.Cover(spdx.GetString())));
}
