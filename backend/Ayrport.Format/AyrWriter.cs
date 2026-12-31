using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Ayrport.Format;

/// <summary>
/// Writes the records of an <c>.ayr</c> file, one entry after the other, in the only layout that the format allows
/// (ZIP-3 and ZIP-5 to ZIP-9). .NET's own writer adds what it forbids. This one doesn't look at names and contents:
/// open what it wrote (<see cref="AyrFile.OpenAsync"/>) before anybody gets it.
/// </summary>
/// <param name="to">Empty, with a position that can be set. It stays the caller's.</param>
internal sealed class AyrWriter(Stream to)
{
    private const int HeaderBytes = 30, NameIsUtf8 = 0x0800, FirstOfJanuary1980 = 0x00210000;

    private readonly MemoryStream _directory = new();
    private int _count;

    /// <summary>Adds an entry with this content, stored as it is or compressed.</summary>
    public async Task AddAsync(string name, Stream content, bool stored, CancellationToken ct)
    {
        var at = to.Position;
        await to.WriteAsync(new byte[HeaderBytes + Encoding.UTF8.GetByteCount(name)], ct);
        var begin = to.Position;
        var crc = new Crc32();
        var buffer = new byte[64 * 1024];
        long size = 0;
        var read = await content.ReadAsync(buffer, ct);
        // For no data at all, .NET's Deflate writes nothing, which isn't Deflate data.
        stored |= read == 0;
        await using (var packed = stored ? null : new DeflateStream(to, CompressionLevel.Optimal, leaveOpen: true))
            for (; read > 0; read = await content.ReadAsync(buffer, ct))
            {
                size += read;
                crc.Append(buffer.AsSpan(0, read));
                await (packed ?? to).WriteAsync(buffer.AsMemory(0, read), ct);
            }
        var end = to.Position;
        await HeaderAsync(name, at, stored, crc.Value, end - begin, size, ct);
        to.Position = end;
    }

    /// <summary>Adds an entry of another file as it is there, without unpacking it.</summary>
    public async Task CopyAsync(AyrEntry entry, Stream from, CancellationToken ct)
    {
        await HeaderAsync(entry.Name, to.Position, entry.Stored, entry.Crc, entry.PackedSize, entry.Size, ct);
        await new Part(from, entry.Offset, entry.PackedSize).CopyToAsync(to, ct);
    }

    public async Task FinishAsync(CancellationToken ct)
    {
        var start = to.Position;
        _directory.Position = 0;
        await _directory.CopyToAsync(to, ct);
        var end = new byte[22];
        U32(end, 0, 0x06054b50);
        U16(end, 8, _count);
        U16(end, 10, _count);
        U32(end, 12, _directory.Length);
        U32(end, 16, start);
        await to.WriteAsync(end, ct);
        if (_count >= ushort.MaxValue || to.Position >= uint.MaxValue)
            throw AyrLimits.TooLarge("The file is too large for a ZIP without additions.");
    }

    private async Task HeaderAsync(string name, long at, bool stored, uint crc, long packed, long size, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        // What both headers have, from the version to the length of the extra field.
        var common = new byte[26];
        U16(common, 0, 20);
        U16(common, 2, NameIsUtf8);
        U16(common, 4, stored ? 0 : 8);
        U32(common, 6, FirstOfJanuary1980);
        U32(common, 10, crc);
        U32(common, 14, packed);
        U32(common, 18, size);
        U16(common, 22, bytes.Length);

        var header = new byte[HeaderBytes];
        U32(header, 0, 0x04034b50);
        common.CopyTo(header, 4);
        to.Position = at;
        await to.WriteAsync(header, ct);
        await to.WriteAsync(bytes, ct);

        var record = new byte[46];
        U32(record, 0, 0x02014b50);
        U16(record, 4, 20);
        common.CopyTo(record, 6);
        U32(record, 42, at);
        _directory.Write(record);
        _directory.Write(bytes);
        _count++;
    }

    private static void U16(byte[] bytes, int at, int value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), (ushort)value);

    private static void U32(byte[] bytes, int at, long value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), (uint)value);
}
