using System.Buffers.Binary;
using System.Text;
using SkiaSharp;

namespace Ayrport.Tests.Media;

/// <summary>Builds real and deliberately hostile images in memory, so no binary fixtures are checked in.</summary>
public static class TestImages
{
    public static byte[] Png(int width, int height, SKColor? color = null) =>
        Encode(width, height, SKEncodedImageFormat.Png, 100, color);

    public static byte[] Jpeg(int width, int height, SKColor? color = null) =>
        Encode(width, height, SKEncodedImageFormat.Jpeg, 90, color);

    public static byte[] Webp(int width, int height, SKColor? color = null) =>
        Encode(width, height, SKEncodedImageFormat.Webp, 80, color);

    /// <summary>A left half of one colour and a right half of another, to see orientation and cropping.</summary>
    public static byte[] SplitPng(int width, int height, SKColor left, SKColor right)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            using var paint = new SKPaint { Color = left };
            canvas.DrawRect(0, 0, width / 2f, height, paint);
            paint.Color = right;
            canvas.DrawRect(width / 2f, 0, width / 2f, height, paint);
        }
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    public static byte[] SplitJpeg(int width, int height, SKColor left, SKColor right)
    {
        using var bitmap = SKBitmap.Decode(SplitPng(width, height, left, right));
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Jpeg, 95).ToArray();
    }

    private static byte[] Encode(int width, int height, SKEncodedImageFormat format, int quality, SKColor? color)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(color ?? new SKColor(40, 90, 160));
            using var paint = new SKPaint { Color = SKColors.Orange };
            canvas.DrawCircle(width / 2f, height / 2f, Math.Min(width, height) / 3f, paint);
        }
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(format, quality).ToArray();
    }

    /// <summary>Inserts a chunk (with a correct CRC) just after a PNG's IHDR.</summary>
    public static byte[] WithPngChunk(byte[] png, string type, byte[] data)
    {
        const int afterHeader = 8 + 12 + 13;
        var chunk = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)data.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 4);
        data.CopyTo(chunk, 8);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), Crc32(chunk.AsSpan(4, 4 + data.Length)));
        return [.. png.AsSpan(0, afterHeader), .. chunk, .. png.AsSpan(afterHeader)];
    }

    public static byte[] PngText(byte[] png, string keyword, string text) =>
        WithPngChunk(png, "tEXt", [.. Encoding.Latin1.GetBytes(keyword), 0, .. Encoding.Latin1.GetBytes(text)]);

    /// <summary>A PNG whose header claims <paramref name="width"/> × <paramref name="height"/> but whose data is tiny.</summary>
    public static byte[] PngBomb(int width, int height)
    {
        var png = Png(200, 200);
        var patched = (byte[])png.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(patched.AsSpan(16), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(patched.AsSpan(20), (uint)height);
        BinaryPrimitives.WriteUInt32BigEndian(patched.AsSpan(29), Crc32(patched.AsSpan(12, 17)));
        return patched;
    }

    /// <summary>Inserts a segment just after a JPEG's SOI.</summary>
    public static byte[] WithJpegSegment(byte[] jpeg, byte marker, byte[] payload)
    {
        var segment = new byte[4 + payload.Length];
        segment[0] = 0xFF;
        segment[1] = marker;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), (ushort)(payload.Length + 2));
        payload.CopyTo(segment, 4);
        return [.. jpeg.AsSpan(0, 2), .. segment, .. jpeg.AsSpan(2)];
    }

    /// <summary>An APP1 Exif segment holding only an orientation tag.</summary>
    public static byte[] WithExifOrientation(byte[] jpeg, ushort orientation, string? note = null)
    {
        var tiff = new List<byte>();
        tiff.AddRange("MM"u8.ToArray());
        tiff.AddRange([0x00, 0x2A, 0x00, 0x00, 0x00, 0x08]);
        var entries = note is null ? 1 : 2;
        tiff.AddRange([0x00, (byte)entries]);
        // Orientation (0x0112), SHORT, one value.
        tiff.AddRange([0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01, (byte)(orientation >> 8), (byte)orientation, 0, 0]);
        byte[] noteBytes = note is null ? [] : [.. Encoding.ASCII.GetBytes(note), 0];
        if (note is not null)
        {
            // ImageDescription (0x010E), ASCII, stored after the IFD.
            var offset = 8 + 2 + entries * 12 + 4;
            tiff.AddRange([0x01, 0x0E, 0x00, 0x02]);
            tiff.AddRange(BigEndian((uint)noteBytes.Length));
            tiff.AddRange(BigEndian((uint)offset));
        }
        tiff.AddRange([0, 0, 0, 0]);
        tiff.AddRange(noteBytes);
        return WithJpegSegment(jpeg, 0xE1, [.. "Exif\0\0"u8.ToArray(), .. tiff]);
    }

    /// <summary>A WebP that says it is animated: VP8X with the animation flag, then ANIM and one ANMF frame.</summary>
    public static byte[] AnimatedWebp(int width, int height)
    {
        var frame = Webp(width, height);
        var image = frame.AsSpan(12).ToArray();
        var vp8x = new byte[10];
        vp8x[0] = 0x02;
        WriteUInt24(vp8x.AsSpan(4), width - 1);
        WriteUInt24(vp8x.AsSpan(7), height - 1);
        var anmf = new byte[16 + image.Length];
        WriteUInt24(anmf.AsSpan(6), width - 1);
        WriteUInt24(anmf.AsSpan(9), height - 1);
        image.CopyTo(anmf, 16);
        return Riff([Chunk("VP8X", vp8x), Chunk("ANIM", new byte[6]), Chunk("ANMF", anmf)]);
    }

    /// <summary>Wraps a simple WebP's image chunk in an extended file with extra chunks.</summary>
    public static byte[] ExtendedWebp(byte[] simple, int width, int height, byte flags, params byte[][] extraChunks)
    {
        var vp8x = new byte[10];
        vp8x[0] = flags;
        WriteUInt24(vp8x.AsSpan(4), width - 1);
        WriteUInt24(vp8x.AsSpan(7), height - 1);
        return Riff([Chunk("VP8X", vp8x), .. extraChunks, simple.AsSpan(12).ToArray()]);
    }

    public static byte[] Chunk(string type, byte[] payload)
    {
        var padded = payload.Length + (payload.Length & 1);
        var chunk = new byte[8 + padded];
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4), (uint)payload.Length);
        payload.CopyTo(chunk, 8);
        return chunk;
    }

    public static IReadOnlyList<string> WebpChunks(byte[] webp)
    {
        var chunks = new List<string>();
        for (var position = 12; position + 8 <= webp.Length;)
        {
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(webp.AsSpan(position + 4));
            chunks.Add(Encoding.ASCII.GetString(webp, position, 4));
            position += 8 + size + (size & 1);
        }
        return chunks;
    }

    private static byte[] Riff(byte[][] chunks)
    {
        var body = chunks.SelectMany(c => c).ToArray();
        var file = new byte[12 + body.Length];
        "RIFF"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)(4 + body.Length));
        "WEBP"u8.CopyTo(file.AsSpan(8));
        body.CopyTo(file, 12);
        return file;
    }

    private static void WriteUInt24(Span<byte> target, int value)
    {
        target[0] = (byte)value;
        target[1] = (byte)(value >> 8);
        target[2] = (byte)(value >> 16);
    }

    private static byte[] BigEndian(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }
}
