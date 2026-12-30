using System.Text.RegularExpressions;
using Ayrport.Infrastructure.Database;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Ayrport.Api.MediaJobs;

/// <summary>Only original licensed clips and plain-text narration. No reference audio, SSML or speaker uploads.</summary>
internal static class JobAudio
{
    public const int Maximum = 4 * 1024 * 1024;

    // Both admission and dispatch must see consent and a currently authorized voice.
    public static bool Allowed(MediaRequest input, MediaOffer offer) =>
        input.Rights && input.Image == null && input.Mask == null &&
        Allowed(offer, input.Prompt, input.Voice, input.Language, input.Pace);

    public static bool Allowed(MediaJob job, MediaOffer offer) =>
        job.RightsApprovedAt != null && job.Source == null && job.Mask == null && job.Prompt != null &&
        Allowed(offer, job.Prompt, job.Voice, job.Language, job.Pace);

    // Early refusals supplement the licensed gateway's mandatory input and output rights/safety checks.
    private static bool Allowed(MediaOffer offer, string prompt, string? voice, string? language, double? pace)
    {
        const RegexOptions flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
        if (Regex.IsMatch(prompt, @"\b(?:clon(?:e|ing)|imitat(?:e|ion|ing)|impersonat(?:e|ion|ing)|" +
            @"in the style of|copyrighted|cover version|reproduce|recreate|copy the (?:melody|song|recording))\b",
            flags)) return false;

        // Audio covers non-vocal sounds. Speech always uses a fixed synthetic speaker and plain text.
        if (offer.Voices == null)
            return voice == null && language == null && pace == null &&
                !Regex.IsMatch(prompt, @"\b(?:voice|vocals?|lyrics?|sing(?:er|ing)?|speech|narrat(?:e|or|ion)|sounds? like)\b", flags);
        return prompt.IndexOfAny(['\r', '\n', '\u0085', '\u2028', '\u2029']) < 0 &&
            pace is >= 0.5 and <= 2 && voice != null && language != null &&
            offer.Voices.Contains(voice) && offer.Languages!.Contains(language);
    }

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
