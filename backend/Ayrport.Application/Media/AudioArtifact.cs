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

    public static bool ValidClip(int start, int duration) =>
        duration is >= 5 and <= MaxClipSeconds && start >= 0 && start <= MaxSeconds - duration;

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
            if (i + 4 > output.Length || output[i] != 255 || output[i + 1] != 251 || (output[i + 2] & 252) != 144)
                throw new InvalidDataException("Unexpected audio frame or metadata.");
            i += 417 + ((output[i + 2] >> 1) & 1);
            if (i > output.Length) throw new InvalidDataException("Incomplete audio frame.");
            samples += 1152;
        }
        if (samples < frames || samples - frames > 3456)
            throw new InvalidDataException("Audio length mismatch.");
    }
}
