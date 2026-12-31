using System.Buffers.Binary;
using System.Text;
using Ayrport.Domain.Media;

namespace Ayrport.Application.Media;

/// <summary>The format and dimensions an upload declares in its header.</summary>
/// <param name="Length">The image's own bytes, from the file's first: a decoder gets these and nothing after them.</param>
public sealed record ImageHeader(ImageFormat Format, int Width, int Height, int Length);

/// <summary>
/// Reads an upload's container structure in managed code, without decoding a pixel. It accepts only
/// a PNG, JPEG or WebP that runs to its end marker, holds one still image within the dimension limits, and carries no
/// other file format in its metadata. Only a JPEG may have something after its end: phones put a second picture or data
/// of their own there, which no decoder is given. The API runs it before storing an upload; the isolated processor runs
/// it again before the codec sees the bytes.
/// </summary>
public static class ImageHeaderInspector
{
    private static readonly byte[] PngSignature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    // Another file format hidden in a metadata chunk or segment makes a polyglot: archives, PDF, markup and script.
    private static readonly byte[][] BinarySignatures =
    [
        "PK\u0003\u0004"u8.ToArray(), "PK\u0005\u0006"u8.ToArray(), "PK\u0001\u0002"u8.ToArray(), "%PDF-"u8.ToArray()
    ];
    private static readonly byte[][] MarkupSignatures =
        ["<script"u8.ToArray(), "<html"u8.ToArray(), "<iframe"u8.ToArray(), "<svg"u8.ToArray(),
         "<!doctype"u8.ToArray(), "<body"u8.ToArray(), "<object"u8.ToArray(), "<embed"u8.ToArray()];

    public static ImageHeader Inspect(ReadOnlySpan<byte> data, MediaProfile? profile = null)
    {
        if (data.Length > WorkMediaLimits.MaxBytes)
            throw new MediaRejectedException(MediaRejectedException.TooLarge,
                $"Graphics can be at most {WorkMediaLimits.MaxBytes / (1024 * 1024)} MiB.");
        var header = data.StartsWith(PngSignature) ? Png(data)
            : data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF ? Jpeg(data)
            : data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8)
                ? Webp(data, strictOutput: false)
            : throw new MediaRejectedException(MediaRejectedException.Unsupported,
                "Upload a still PNG, JPEG or WebP file.");
        CheckDimensions(header.Width, header.Height, profile);
        return header;
    }

    /// <summary>The dimension rules: sides, total pixels and the profile's minimum.</summary>
    public static void CheckDimensions(int width, int height, MediaProfile? profile)
    {
        if (width < 1 || height < 1 || width > WorkMediaLimits.MaxSide || height > WorkMediaLimits.MaxSide ||
            (long)width * height > WorkMediaLimits.MaxPixels)
            throw new MediaRejectedException(MediaRejectedException.Dimensions,
                $"Graphics can be at most {WorkMediaLimits.MaxSide} pixels on a side and " +
                $"{WorkMediaLimits.MaxPixels / 1_000_000} million pixels in all.");
        var (shortSide, longSide) = (Math.Min(width, height), Math.Max(width, height));
        if (profile == MediaProfile.Logo && shortSide < WorkMediaLimits.MinLogoSide)
            throw new MediaRejectedException(MediaRejectedException.Dimensions,
                $"A logo must be at least {WorkMediaLimits.MinLogoSide} × {WorkMediaLimits.MinLogoSide} pixels.");
        if (profile == MediaProfile.Gallery &&
            (longSide < WorkMediaLimits.MinGalleryLongSide || shortSide < WorkMediaLimits.MinGalleryShortSide))
            throw new MediaRejectedException(MediaRejectedException.Dimensions,
                $"A gallery picture must be at least {WorkMediaLimits.MinGalleryLongSide} × " +
                $"{WorkMediaLimits.MinGalleryShortSide} pixels.");
    }

    private static ImageHeader Png(ReadOnlySpan<byte> data)
    {
        var position = PngSignature.Length;
        int? width = null, height = null;
        var sawImageData = false;
        while (true)
        {
            if (position > data.Length - 12)
                throw Invalid("The PNG is truncated.");
            var length = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
            var type = data.Slice(position + 4, 4);
            if (length > int.MaxValue || length > (uint)(data.Length - position - 12))
                throw Invalid("The PNG is truncated.");
            foreach (var letter in type)
                if (letter is not (>= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z'))
                    throw Invalid("The PNG has a malformed chunk.");
            var payload = data.Slice(position + 8, (int)length);
            if (width is null)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13)
                    throw Invalid("The PNG has no header.");
                width = ReadDimension(BinaryPrimitives.ReadUInt32BigEndian(payload));
                height = ReadDimension(BinaryPrimitives.ReadUInt32BigEndian(payload[4..]));
            }
            else if (type.SequenceEqual("IDAT"u8))
                sawImageData = true;
            else if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8))
                throw Invalid("Animated PNG and WebP files aren't supported. Use a still picture.");
            else if (type.SequenceEqual("IEND"u8))
            {
                if (!sawImageData)
                    throw Invalid("The PNG has no image data.");
                if (position + 12 + (int)length != data.Length)
                    throw Invalid("The file has data after the image.");
                return new(ImageFormat.Png, width.Value, height!.Value, data.Length);
            }
            else
                RejectEmbeddedFormats(payload);
            position += 12 + (int)length;
        }
    }

    private static ImageHeader Jpeg(ReadOnlySpan<byte> data)
    {
        var position = 2;
        int? width = null, height = null;
        while (true)
        {
            if (position >= data.Length)
                throw Invalid("The JPEG is truncated.");
            if (data[position] != 0xFF)
                throw Invalid("The JPEG has a malformed segment.");
            while (position < data.Length && data[position] == 0xFF)
                position++;
            if (position >= data.Length)
                throw Invalid("The JPEG is truncated.");
            var marker = data[position++];
            if (marker == 0xD9)
            {
                if (width is null)
                    throw Invalid("The JPEG has no frame.");
                return new(ImageFormat.Jpeg, width.Value, height!.Value, position);
            }
            if (marker is 0x00 or 0xD8)
                throw Invalid("The JPEG has a malformed segment.");
            if (marker is >= 0xD0 and <= 0xD7 or 0x01)
                continue;
            if (position > data.Length - 2)
                throw Invalid("The JPEG is truncated.");
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[position..]);
            if (length < 2 || length > data.Length - position)
                throw Invalid("The JPEG is truncated.");
            var segment = data.Slice(position + 2, length - 2);
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                if (segment.Length < 6)
                    throw Invalid("The JPEG has a malformed frame header.");
                if (width is null)
                {
                    height = BinaryPrimitives.ReadUInt16BigEndian(segment[1..]);
                    width = BinaryPrimitives.ReadUInt16BigEndian(segment[3..]);
                    if (width == 0 || height == 0)
                        throw Invalid("The JPEG doesn't declare its size.");
                }
            }
            else if (marker is >= 0xE0 and <= 0xEF or 0xFE)
                RejectEmbeddedFormats(segment);
            position += length;
            if (marker != 0xDA)
                continue;
            if (width is null)
                throw Invalid("The JPEG has no frame.");
            // Entropy-coded data runs to the next marker: 0xFF followed by neither a stuffed 0x00 nor a restart.
            while (true)
            {
                var next = data[position..].IndexOf((byte)0xFF);
                if (next < 0 || position + next + 1 >= data.Length)
                    throw Invalid("The JPEG is truncated.");
                position += next;
                var following = data[position + 1];
                if (following is 0x00 or >= 0xD0 and <= 0xD7)
                    position += 2;
                else if (following == 0xFF)
                    position += 1;
                else
                    break;
            }
        }
    }

    /// <summary>
    /// Reads a WebP's RIFF structure. An upload may carry metadata chunks (checked for other formats); a processor
    /// output (<paramref name="strictOutput"/>) may hold only image and alpha chunks.
    /// </summary>
    public static ImageHeader Webp(ReadOnlySpan<byte> data, bool strictOutput)
    {
        if (data.Length < 20 || !data[..4].SequenceEqual("RIFF"u8) || !data[8..12].SequenceEqual("WEBP"u8))
            throw Invalid("The WebP is truncated.");
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        if ((long)riffSize + 8 != data.Length)
            throw Invalid(riffSize + 8L > data.Length ? "The WebP is truncated." : "The file has data after the image.");
        var position = 12;
        var first = true;
        var extended = false;
        var imageChunks = 0;
        var chunks = 0;
        int width = 0, height = 0;
        while (position < data.Length)
        {
            if (position > data.Length - 8)
                throw Invalid("The WebP has a malformed chunk.");
            var type = data.Slice(position, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(position + 4)..]);
            var padded = (long)size + (size & 1);
            if (padded > data.Length - position - 8)
                throw Invalid("The WebP has a malformed chunk.");
            var payload = data.Slice(position + 8, (int)size);
            if (type.SequenceEqual("VP8 "u8))
            {
                if (payload.Length < 10 || (payload[0] & 1) != 0 ||
                    payload[3] != 0x9D || payload[4] != 0x01 || payload[5] != 0x2A)
                    throw Invalid("The WebP has a malformed image.");
                imageChunks++;
                if (!extended)
                {
                    width = BinaryPrimitives.ReadUInt16LittleEndian(payload[6..]) & 0x3FFF;
                    height = BinaryPrimitives.ReadUInt16LittleEndian(payload[8..]) & 0x3FFF;
                }
            }
            else if (type.SequenceEqual("VP8L"u8))
            {
                if (payload.Length < 5 || payload[0] != 0x2F)
                    throw Invalid("The WebP has a malformed image.");
                var bits = BinaryPrimitives.ReadUInt32LittleEndian(payload[1..]);
                if (bits >> 29 != 0)
                    throw Invalid("The WebP has a malformed image.");
                imageChunks++;
                if (!extended)
                {
                    width = (int)(bits & 0x3FFF) + 1;
                    height = (int)((bits >> 14) & 0x3FFF) + 1;
                }
            }
            else if (type.SequenceEqual("VP8X"u8))
            {
                if (!first || payload.Length < 10)
                    throw Invalid("The WebP has a malformed header.");
                var flags = payload[0];
                if ((flags & 0x02) != 0)
                    throw Invalid("Animated PNG and WebP files aren't supported. Use a still picture.");
                // An output may say it has alpha, and nothing else: no ICC, EXIF or XMP.
                if (strictOutput && (flags & ~0x10) != 0)
                    throw Invalid("The WebP declares metadata.");
                extended = true;
                width = 1 + (payload[4] | payload[5] << 8 | payload[6] << 16);
                height = 1 + (payload[7] | payload[8] << 8 | payload[9] << 16);
            }
            else if (type.SequenceEqual("ANIM"u8) || type.SequenceEqual("ANMF"u8))
                throw Invalid("Animated PNG and WebP files aren't supported. Use a still picture.");
            else if (type.SequenceEqual("ALPH"u8))
            {
                if (!extended)
                    throw Invalid("The WebP has a malformed chunk.");
            }
            else if (strictOutput)
                throw Invalid("The WebP has a metadata chunk.");
            else
                RejectEmbeddedFormats(payload);
            if (first && !extended && imageChunks == 0)
                throw Invalid("The WebP has no image.");
            first = false;
            chunks++;
            position += 8 + (int)padded;
        }
        // A simple WebP is its image chunk alone; an extended one has exactly one image chunk among the others.
        if (imageChunks != 1 || (!extended && chunks != 1))
            throw Invalid("A WebP must hold exactly one image.");
        return new(ImageFormat.Webp, width, height, data.Length);
    }

    private static int ReadDimension(uint value) => value is 0 or > int.MaxValue
        ? throw Invalid("The image doesn't declare its size.")
        : (int)value;

    private static void RejectEmbeddedFormats(ReadOnlySpan<byte> payload)
    {
        foreach (var signature in BinarySignatures)
            if (payload.IndexOf(signature) >= 0)
                throw Invalid("The image carries another file format.");
        for (var start = payload.IndexOf((byte)'<'); start >= 0;)
        {
            var rest = payload[start..];
            foreach (var markup in MarkupSignatures)
                if (rest.Length >= markup.Length &&
                    Ascii.EqualsIgnoreCase(rest[..markup.Length], markup))
                    throw Invalid("The image carries markup or script.");
            var next = rest[1..].IndexOf((byte)'<');
            start = next < 0 ? -1 : start + 1 + next;
        }
    }

    private static MediaRejectedException Invalid(string message) => new(MediaRejectedException.Invalid, message);
}
