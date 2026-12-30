using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using Ayrport.Application.Media;
using Ayrport.Domain.Media;

namespace Ayrport.Api.MediaJobs;

/// <summary>
/// Only the canvas PNG subset crosses the gateway boundary. The container inspector checks bounds and
/// dimensions. Check chunk checksums, refuse arbitrary metadata and bound inflation to exactly the expected
/// scanlines without invoking an image codec. Destination media still goes through its isolated processor.
/// </summary>
internal static class JobImage
{
    public const int Maximum = 4 * 1024 * 1024;

    public static (int Width, int Height)? Size(byte[]? image)
    {
        if (image is not { Length: > 0 and <= Maximum }) return null;
        try
        {
            var header = ImageHeaderInspector.Inspect(image, profile: null);
            if (header.Format != ImageFormat.Png || image[24] != 8 || image[25] is not (2 or 6) ||
                image[26] != 0 || image[27] != 0 || image[28] != 0) return null;

            using var data = new MemoryStream();
            for (var position = 8; position < image.Length;)
            {
                var chunk = image.AsSpan(position);
                var length = BinaryPrimitives.ReadInt32BigEndian(chunk);
                var type = chunk.Slice(4, 4);
                if (Crc32.HashToUInt32(chunk.Slice(4, length + 4)) !=
                    BinaryPrimitives.ReadUInt32BigEndian(chunk[(8 + length)..])) return null;
                if (type.SequenceEqual("IDAT"u8)) data.Write(chunk.Slice(8, length));
                else if (type.SequenceEqual("IEND"u8))
                {
                    if (length != 0) return null;
                }
                else if (position != 8 && (data.Length != 0 ||
                    !(type.SequenceEqual("sRGB"u8) && length == 1 ||
                      type.SequenceEqual("sBIT"u8) && length is 3 or 4 ||
                      type.SequenceEqual("gAMA"u8) && length == 4 ||
                      type.SequenceEqual("pHYs"u8) && length == 9 ||
                      type.SequenceEqual("cHRM"u8) && length == 32))) return null;
                position += length + 12;
            }
            data.Position = 0;
            using var pixels = new ZLibStream(data, CompressionMode.Decompress);
            var row = new byte[1 + header.Width * (image[25] == 2 ? 3 : 4)];
            for (var y = 0; y < header.Height; y++)
            {
                pixels.ReadExactly(row);
                if (row[0] > 4) return null;
            }
            return pixels.ReadByte() == -1 && data.Position == data.Length ? (header.Width, header.Height) : null;
        }
        catch (Exception e) when (e is MediaRejectedException or InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }
}
