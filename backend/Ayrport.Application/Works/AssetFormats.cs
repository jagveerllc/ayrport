using System.Text;
using System.Text.Json;
using Ayrport.Application.Media;
using Ayrport.Domain.Media;

namespace Ayrport.Application.Works;

/// <summary>Private originals are downloads. Playback, edition and listing pipelines still check their own inputs.</summary>
internal static class AssetFormats
{
    private static bool Text(string? value, int max) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);

    /// <summary>RIFF with WAVE, an ID3 tag, or the first frame of an MP3; null for anything else.</summary>
    private static string? RecordingType(ReadOnlySpan<byte> start) =>
        start.Length >= 12 && start[..4].SequenceEqual("RIFF"u8) && start[8..12].SequenceEqual("WAVE"u8) ? "audio/wav"
        : start.StartsWith("ID3"u8) || start.Length >= 2 && start[0] == 0xFF && (start[1] & 0xE6) == 0xE2 ? "audio/mpeg" : null;

    public static AssetOutcome Check(AssetUpload upload)
    {
        if (!Text(upload.Name, 160) || !Text(upload.Rights, 1000) ||
            upload.Tags is { Length: > 20 } || upload.Tags?.Any(tag => !Text(tag, 48)) == true ||
            upload.Dependencies is { Length: > 256 } || !WorkDrafts.IsSha256(upload.Sha256) || upload.Bytes <= 0)
            return AssetOutcome.Invalid;
        var limit = (upload.Kind, upload.ContentType) switch
        {
            ("image", "image/png" or "image/jpeg" or "image/webp") => WorkMediaLimits.MaxBytes,
            ("image", "image/svg+xml") => WorkMediaLimits.MaxSvgBytes,
            ("audio", "audio/wav" or "audio/mpeg") => WorkDrafts.MaxFileBytes,
            ("graphics" or "sound", "application/json") => WorkDrafts.MaxFileBytes,
            _ => 0
        };
        if (limit == 0) return AssetOutcome.Invalid;
        return upload.Bytes > limit ? AssetOutcome.TooLarge : AssetOutcome.Ok;
    }

    public static bool Matches(string contentType, ReadOnlySpan<byte> content)
    {
        try
        {
            switch (contentType)
            {
                case "application/json":
                    // Validate the complete UTF-8 document without allocating a second copy of embedded images.
                    new UTF8Encoding(false, true).GetCharCount(content);
                    var json = new Utf8JsonReader(content, new JsonReaderOptions { MaxDepth = 64 });
                    if (!json.Read() || json.TokenType != JsonTokenType.StartObject) return false;
                    json.Skip();
                    return !json.Read();
                case "image/svg+xml":
                    VectorGraphic.Read(content);
                    return true;
                case "audio/mpeg" or "audio/wav":
                    return RecordingType(content) == contentType;
                default:
                    return ImageHeaderInspector.Inspect(content).Format switch
                    {
                        ImageFormat.Png => contentType == "image/png",
                        ImageFormat.Jpeg => contentType == "image/jpeg",
                        ImageFormat.Webp => contentType == "image/webp",
                        _ => false
                    };
            }
        }
        catch (Exception error) when (error is MediaRejectedException or JsonException or DecoderFallbackException)
        {
            return false;
        }
    }
}
