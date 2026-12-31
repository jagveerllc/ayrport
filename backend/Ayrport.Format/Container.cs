using System.Buffers.Binary;
using System.Text;

namespace Ayrport.Format;

/// <summary>
/// The records of the ZIP, read without unpacking anything. .NET's own reader takes the central directory's word and
/// skips what contradicts it, so a file could show it one content and another program a different one. This one
/// compares every record with the only layout that the format allows (ZIP-3 and ZIP-5 to ZIP-9).
/// </summary>
/// <param name="Entries">Every entry, in the order of the file.</param>
/// <param name="Fault">
/// The first broken rule that doesn't keep a reader from finding the first two entries. It counts only after the version of
/// the format is known, because another version may have other rules (VER-2). When there is one, the others may be missing.
/// </param>
internal sealed record Container(IReadOnlyList<AyrEntry> Entries, AyrException? Fault)
{
    internal const int MaxNameBytes = 240;
    private const int EndBytes = 22, DirectoryBytes = 46, HeaderBytes = 30;

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    /// <exception cref="AyrException">The central directory or one of the first two entries can't be found.</exception>
    public static async Task<Container> ReadAsync(Stream file, CancellationToken ct)
    {
        AyrException? fault = null;
        void Broken(string rule, string message, string? name = null) =>
            fault ??= AyrException.Refuse(rule, message, name);

        // Most reads are a few bytes. The buffer doesn't own the file, so it isn't disposed.
        var input = new BufferedStream(file, 4096);
        var end = new byte[EndBytes];
        var endAt = file.Length - EndBytes;
        if (endAt < 0)
            throw NotFound("The file is too short for a ZIP.");
        input.Position = endAt;
        await input.ReadExactlyAsync(end, ct);
        if (U32(end, 0) != 0x06054b50)
            throw NotFound("The file doesn't end with the end record of a ZIP.");
        int count = U16(end, 10);
        long directoryAt = U32(end, 16);
        if (directoryAt + U32(end, 12) != endAt)
            throw NotFound("The end record doesn't fit the file.");
        if (U16(end, 4) != 0 || U16(end, 6) != 0)
            Broken("ZIP-7", "The ZIP is split into parts.");
        if (U16(end, 8) != count)
            Broken("ZIP-6", "The end record has two numbers of entries.");
        if (U16(end, 20) != 0)
            Broken("ZIP-7", "The ZIP has a comment.");
        if (count == ushort.MaxValue)
            Broken("ZIP-9", "The ZIP has more entries than the format allows.");

        // The central directory.
        var records = new List<(byte[] Record, byte[] Name)>();
        input.Position = directoryAt;
        for (var at = directoryAt; at < endAt;)
        {
            if (records.Count == ushort.MaxValue)
                throw AyrException.Refuse("ZIP-9", "The ZIP has more entries than the format allows.");
            if (at + DirectoryBytes > endAt)
                throw NotFound("The central directory has another size than its entries.");
            var record = new byte[DirectoryBytes];
            await input.ReadExactlyAsync(record, ct);
            int nameBytes = U16(record, 28), behind = U16(record, 30) + U16(record, 32);
            at += DirectoryBytes + nameBytes + behind;
            if (U32(record, 0) != 0x02014b50 || at > endAt)
                throw NotFound("The central directory is broken.");
            var name = new byte[Math.Min(nameBytes, MaxNameBytes)];
            await input.ReadExactlyAsync(name, ct);
            input.Position = at;
            records.Add((record, name));

            if (nameBytes > MaxNameBytes)
                Broken("ZIP-11", "A name is longer than 240 bytes.");
            if (U16(record, 30) != 0)
                Broken("ZIP-9", "An entry has an extra field.");
            if (U16(record, 32) != 0)
                Broken("ZIP-7", "An entry has a comment.");
            if (U16(record, 34) != 0)
                Broken("ZIP-7", "The ZIP is split into parts.");
        }
        if (records.Count != count)
            Broken("ZIP-6", "The number of entries is wrong.");

        // The entries themselves, each where the one before it ends.
        var entries = new List<AyrEntry>(records.Count);
        var header = new byte[HeaderBytes];
        long next = 0;
        foreach (var (record, nameBytes) in records)
        {
            var name = Name(nameBytes);
            int flags = U16(record, 8), method = U16(record, 10);
            long packed = U32(record, 20), size = U32(record, 24), headerAt = U32(record, 42);
            var isThere = headerAt + HeaderBytes <= directoryAt;
            if (isThere)
            {
                input.Position = headerAt;
                await input.ReadExactlyAsync(header, ct);
            }
            var dataAt = headerAt + HeaderBytes + U16(header, 26) + U16(header, 28);
            if (!isThere || U32(header, 0) != 0x04034b50 || dataAt + packed > directoryAt)
            {
                const string message = "An entry isn't where the central directory says.";
                if (entries.Count < 2)
                    throw NotFound(message, name);
                Broken("ZIP-6", message, name);
                break;
            }
            var sameName = U16(header, 26) == U16(record, 28);
            if (sameName)
            {
                var again = new byte[nameBytes.Length];
                await input.ReadExactlyAsync(again, ct);
                sameName = again.AsSpan().SequenceEqual(nameBytes);
            }

            if (headerAt != next)
                Broken("ZIP-6", "An entry doesn't begin where the one before it ends.", name);
            next = dataAt + packed;
            // Flags, method, CRC-32 and both sizes. The version and the time between them don't count.
            if (!sameName || U32(header, 6) != U32(record, 8) ||
                !header.AsSpan(14, 12).SequenceEqual(record.AsSpan(16, 12)))
                Broken("ZIP-8", "The two headers of an entry differ.", name);
            if (U16(header, 28) != 0)
                Broken("ZIP-9", "An entry has an extra field.", name);
            if ((flags & ~0x0806) != 0)
                Broken("ZIP-7", "An entry has a flag that isn't allowed.", name);
            if (name is null)
                Broken("ZIP-11", "A name isn't UTF-8.");
            else if ((flags & 0x0800) == 0 && !Ascii.IsValid(name))
                Broken("ZIP-7", "A name outside ASCII isn't marked as UTF-8.", name);
            if (method is not (0 or 8))
                Broken("ZIP-3", "An entry is compressed with another method than Deflate.", name);
            if (packed == uint.MaxValue || size == uint.MaxValue)
                Broken("ZIP-9", "An entry has its size in ZIP64.", name);
            if (method == 0 && packed != size)
                Broken("ZIP-8", "A stored entry has two sizes.", name);
            // The Unix file type: none, a regular file, or a folder for the one name that may end with a slash.
            var type = U32(record, 38) >> 28;
            if (type is not (0 or 8) && !(type == 4 && name == "META-INF/"))
                Broken("ZIP-5", "An entry isn't a regular file.", name);
            if (name == "META-INF/" && size != 0)
                Broken("ZIP-5", "A folder has content.", name);
            entries.Add(new()
            {
                Name = name ?? "", Size = size, PackedSize = packed, Stored = method == 0, Offset = dataAt,
                Crc = U32(record, 16),
            });
        }
        if (next != directoryAt)
            Broken("ZIP-6", "Something is between the last entry and the central directory.");
        return new(entries, fault);
    }

    private static AyrException NotFound(string message, string? where = null) =>
        AyrException.Refuse("ZIP-6", message, where);

    private static string? Name(byte[] bytes)
    {
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { return null; }
    }

    private static ushort U16(byte[] bytes, int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at));
    private static uint U32(byte[] bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at));
}
