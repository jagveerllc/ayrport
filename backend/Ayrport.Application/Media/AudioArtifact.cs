using System.Buffers.Binary;

namespace Ayrport.Application.Media;

/// <summary>A processor returns a fixed header and raw, tag-free 128 kb/s MPEG-1 layer III streams.
/// Neither arbitrary filenames nor a parser for the uploaded media are needed in the trusted worker.</summary>
public sealed record AudioArtifact(int DurationSeconds, int[] Waveform, byte[] Mp3, byte[]? Clip)
{
    public const int MaxInputBytes = 96 * 1024 * 1024;
    public const int MaxSeconds = 900;
    public const int Peaks = 128;
    public const int MaxClipSeconds = 30;
    public const int MaxOutputBytes = (MaxSeconds + MaxClipSeconds + 2) * 16000 + Peaks + 8;

    /// <summary>RIFF with WAVE, an ID3 tag, or the first frame of an MP3; null for anything else.</summary>
    public static string? RecordingType(ReadOnlySpan<byte> start) =>
        start.Length >= 12 && start[..4].SequenceEqual("RIFF"u8) && start[8..12].SequenceEqual("WAVE"u8) ? "audio/wav"
        : start.StartsWith("ID3"u8) || start.Length >= 2 && start[0] == 0xFF && (start[1] & 0xE6) == 0xE2 ? "audio/mpeg" : null;

    public static bool ValidClip(int start, int duration) =>
        duration is >= 5 and <= MaxClipSeconds && start >= 0 && start <= MaxSeconds - duration;

    /// <summary>Which bytes of a stored stream to read for <see cref="Cut"/>: 128 kb/s are 16,000 bytes a second, and a
    /// frame has at most 418.</summary>
    public static (long Offset, int Count) CutRange(long bytes, int start, int duration)
    {
        var offset = Math.Max(0, start * 16000L - 2 * 418);
        return (offset, (int)Math.Clamp((start + duration) * 16000L + 4 * 418 - offset, 0, Math.Max(0, bytes - offset)));
    }

    /// <summary>
    /// The whole frames of a clip, from a part of a stored stream. Null when the recording ends before the clip does. The
    /// first frame may need bits of the one before it, and players start with the next one then, 26 milliseconds later.
    /// </summary>
    public static byte[]? Cut(ReadOnlySpan<byte> part, int duration)
    {
        var frames = (duration * 44100 + 1151) / 1152;
        for (var start = 0; start < part.Length; start++)
        {
            var (end, count) = (start, 0);
            for (; count < frames && FrameBytes(part[end..]) is > 0 and var size; count++) end += size;
            if (count == frames) return part[start..end].ToArray();
        }
        return null;
    }

    /// <summary>The length of the frame that starts here, or 0.</summary>
    private static int FrameBytes(ReadOnlySpan<byte> stream) =>
        stream.Length >= 4 && stream[0] == 255 && stream[1] == 251 && (stream[2] & 252) == 144 &&
        417 + ((stream[2] >> 1) & 1) is var size && size <= stream.Length ? size : 0;

    public static async Task<AudioArtifact> ReadAsync(string path, CancellationToken ct,
        int? clipStartSeconds = null, int? clipDurationSeconds = null)
    {
        await using var file = File.OpenRead(path);
        if (file.Length is < (Peaks + 8 + 417) or > MaxOutputBytes)
            throw new InvalidDataException("Invalid processed audio size.");
        var header = new byte[8 + Peaks];
        await file.ReadExactlyAsync(header, ct);
        var frames = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (frames < 4410 || frames > MaxSeconds * 44100)
            throw new InvalidDataException("Invalid audio duration.");
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4 + Peaks));
        if (length < 417 || length > file.Length - header.Length)
            throw new InvalidDataException("Invalid processed stream size.");
        var output = new byte[length];
        await file.ReadExactlyAsync(output, ct);
        ValidateStream(output, frames);
        byte[]? clip = null;
        if (clipStartSeconds is { } start && clipDurationSeconds is { } duration)
        {
            if (!ValidClip(start, duration) || (start + duration) * 44100 > frames)
                throw new InvalidDataException("Clip out of bounds.");
            clip = new byte[file.Length - file.Position];
            await file.ReadExactlyAsync(clip, ct);
            ValidateStream(clip, duration * 44100);
        }
        if (file.Position != file.Length) throw new InvalidDataException("Unexpected audio data.");
        return new((frames + 44099) / 44100, header.Skip(4).Take(Peaks).Select(b => (int)b).ToArray(), output, clip);
    }

    private static void ValidateStream(byte[] output, int frames)
    {
        // 1152 samples per frame. The encoder adds a short delay and padding at the end.
        var samples = 0;
        for (var i = 0; i < output.Length;)
        {
            var size = FrameBytes(output.AsSpan(i));
            if (size == 0) throw new InvalidDataException("Unexpected audio frame or metadata.");
            i += size;
            samples += 1152;
        }
        if (samples < frames || samples - frames > 3456)
            throw new InvalidDataException("Audio length mismatch.");
    }
}
