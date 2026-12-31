using System.IO.Compression;
using System.Security.Cryptography;

namespace Ayrport.Format;

/// <summary>One file inside an <c>.ayr</c> file.</summary>
public sealed class AyrEntry
{
    /// <summary>Its path, as it is in the contents list. Entries of the source part begin with <c>source/</c>.</summary>
    public required string Name { get; init; }

    /// <summary>Bytes after unpacking.</summary>
    public required long Size { get; init; }

    /// <summary>Bytes in the file.</summary>
    public required long PackedSize { get; init; }

    /// <summary>Whether it is in the file as it is, so that a part of the file is a part of the content.</summary>
    public required bool Stored { get; init; }

    /// <summary>Where its data begins in the file.</summary>
    public required long Offset { get; init; }

    internal uint Crc { get; init; }

    internal AyrEntry() { }

    /// <summary>The media type that the maker gave it. Entries of the source part and in <c>META-INF/</c> have none.</summary>
    public string? Type { get; internal set; }

    /// <summary>What the list says its content has. Null in <c>META-INF/</c>, which is in no list.</summary>
    public string? Sha256 { get; internal set; }

    /// <summary>The content, without any check.</summary>
    internal Stream Open(Stream file) => Stored
        ? new Part(file, Offset, PackedSize)
        : new DeflateStream(new Part(file, Offset, PackedSize), CompressionMode.Decompress);

    /// <summary>Copies the content, checks ZIP-10 and ZIP-18 on the way, and gives its SHA-256.</summary>
    /// <exception cref="AyrException">It is damaged. Nothing that was copied may be used.</exception>
    internal async Task<string> CopyAsync(Stream file, Stream to, CancellationToken ct)
    {
        var part = new Part(file, Offset, PackedSize) { LastByteAlone = !Stored };
        await using Stream content = Stored ? part : new DeflateStream(part, CompressionMode.Decompress);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var crc = new Crc32();
        var buffer = new byte[64 * 1024];
        long size = 0;
        try
        {
            for (int read; (read = await content.ReadAsync(buffer, ct)) > 0;)
            {
                size += read;
                if (size > Size)
                    throw Damaged();
                sha256.AppendData(buffer, 0, read);
                crc.Append(buffer.AsSpan(0, read));
                await to.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        catch (InvalidDataException) { throw Damaged(); }
        if (size != Size || crc.Value != Crc || !Stored && !part.EndsWithItsLastByte)
            throw Damaged();
        return Convert.ToHexStringLower(sha256.GetHashAndReset());
    }

    internal AyrException Damaged() =>
        new(AyrAnswer.Damaged, "ZIP-20", "The content of an entry isn't what the file says of it.", Name);
}
