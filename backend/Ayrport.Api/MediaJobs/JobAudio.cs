using System.Text.RegularExpressions;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Ayrport.Api.MediaJobs;

/// <summary>Only original licensed clips and plain-text narration. No reference audio, SSML or speaker uploads.</summary>
internal static class JobAudio
{
    public const int Maximum = 4 * 1024 * 1024;

    // Early refusals supplement the licensed gateway's mandatory input and output rights/safety checks.
    public static bool Allowed(MediaRequest input, MediaOffer offer) =>
        input.Rights && input.Image == null && input.Mask == null &&
        !Regex.IsMatch(input.Prompt,
            @"\b(?:clon(?:e|ing)|imitat(?:e|ion|ing)|impersonat(?:e|ion|ing)|voice of|sound(?:s)? like|in the style of|copyrighted|cover version|reproduce|recreate|copy the (?:melody|song|recording))\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking) &&
        (input.Operation == "audio" ? !input.HasVoiceSettings :
            input.Prompt.IndexOfAny(['\r', '\n', '\u0085', '\u2028', '\u2029']) < 0 &&
            input.Pace is >= 0.5 and <= 2 && input.Voice != null && input.Language != null &&
            offer.Voices!.Contains(input.Voice) && offer.Languages!.Contains(input.Language));

    // A canonical 44-byte header and exactly one whole-frame data chunk. No metadata, compression,
    // external references or arbitrary trailing chunks can reach the browser's audio decoder.
    public static bool Valid(ReadOnlySpan<byte> wav)
    {
        if (wav.Length is <= 44 or > Maximum || !wav[..4].SequenceEqual("RIFF"u8) ||
            ReadInt32LittleEndian(wav[4..]) != wav.Length - 8 || !wav[8..16].SequenceEqual("WAVEfmt "u8) ||
            ReadInt32LittleEndian(wav[16..]) != 16 || ReadInt16LittleEndian(wav[20..]) != 1 ||
            ReadInt16LittleEndian(wav[34..]) != 16 || !wav[36..40].SequenceEqual("data"u8) ||
            ReadInt32LittleEndian(wav[40..]) != wav.Length - 44) return false;

        var channels = ReadInt16LittleEndian(wav[22..]);
        var rate = ReadInt32LittleEndian(wav[24..]);
        var align = channels * 2;
        var length = wav.Length - 44;
        return channels is 1 or 2 && rate is 16000 or 22050 or 24000 or 32000 or 44100 or 48000 &&
            ReadInt16LittleEndian(wav[32..]) == align && ReadInt32LittleEndian(wav[28..]) == rate * align &&
            length % align == 0 && length >= rate * align / 10 && length <= rate * align * 90;
    }
}
