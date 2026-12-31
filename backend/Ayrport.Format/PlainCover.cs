using System.Buffers.Binary;
using System.IO.Compression;

namespace Ayrport.Format;

/// <summary>A picture for a work whose maker has none yet, because every file needs a cover (LIST-1): one colour that gets darker.</summary>
public static class PlainCover
{
    public const string Name = "cover.png";
    public const string DefaultColor = "#3b4a8f";
    private const int Width = 1200, Height = 675;

    /// <summary>A PNG in this colour, written like <c>color</c> in the contents list.</summary>
    public static byte[] Draw(string? color)
    {
        var top = color is { Length: 7 } && color[0] == '#' && color.Skip(1).All(char.IsAsciiHexDigit) ? color : DefaultColor;
        var (red, green, blue) = (Convert.ToByte(top[1..3], 16), Convert.ToByte(top[3..5], 16), Convert.ToByte(top[5..7], 16));
        using var pixels = new MemoryStream();
        using (var packed = new ZLibStream(pixels, CompressionLevel.Optimal, leaveOpen: true))
        {
            var line = new byte[1 + Width * 3];
            for (var y = 0; y < Height; y++)
            {
                // Down to half of the light, in the same steps for each of the three.
                var light = 1 - 0.5 * y / Height;
                for (var x = 1; x < line.Length; x += 3)
                    (line[x], line[x + 1], line[x + 2]) = ((byte)(red * light), (byte)(green * light), (byte)(blue * light));
                packed.Write(line);
            }
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), Height);
        (header[8], header[9]) = (8, 2); // Eight bits each of red, green and blue.
        return [0x89, .. "PNG\r\n\x1a\n"u8, .. Chunk("IHDR"u8, header), .. Chunk("IDAT"u8, pixels.ToArray()), .. Chunk("IEND"u8, [])];
    }

    private static byte[] Chunk(ReadOnlySpan<byte> type, byte[] data)
    {
        var chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        type.CopyTo(chunk.AsSpan(4));
        data.CopyTo(chunk, 8);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), Crc32.Of(chunk.AsSpan(4, 4 + data.Length)));
        return chunk;
    }
}
