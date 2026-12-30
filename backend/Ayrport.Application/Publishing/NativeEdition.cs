using System.Text;
using System.Text.Json;
using Ayrport.Application.Common;
using Ayrport.Application.Media;

namespace Ayrport.Application.Publishing;

/// <summary>Alternative text and captions are part of the edition and don't follow later Studio edits.</summary>
public sealed record NativeImage(Guid Id, string AltText, string? Caption, string MediaType = "image/webp",
    bool Animated = false);

/// <summary>Only content supplied by a publisher. Never bind a generated image URL, waveform or duration.</summary>
public sealed record EditionInput
{
    public string? Text { get; init; }
    public string Direction { get; init; } = "auto";
    public string? Excerpt { get; init; }
    public Guid[] MediaIds { get; init; } = [];
    public int CoverIndex { get; init; }
    public bool AllowDownload { get; init; }
    public Guid? AudioId { get; init; }
    public Guid? ClipAudioId { get; init; }
    public string? Lyrics { get; init; }

    private static bool Plain(string? value, int limit) => value is null || PlainText.Fits(value, limit);

    public string? Validate(string kind)
    {
        if (MediaIds is null || MediaIds.Length > GameMediaLimits.MaxGalleryImages ||
            MediaIds.Distinct().Count() != MediaIds.Length || MediaIds.Contains(Guid.Empty) ||
            CoverIndex < 0 || CoverIndex >= Math.Max(1, MediaIds.Length)) return "Check your selection of graphics and cover.";
        if (Direction is not ("auto" or "ltr" or "rtl")) return "Select auto, ltr or rtl for the writing direction.";
        if (kind != PublicationKinds.Poem && (!string.IsNullOrEmpty(Text) || !string.IsNullOrEmpty(Excerpt)) ||
            kind != PublicationKinds.Track && (AudioId.HasValue || ClipAudioId.HasValue || !string.IsNullOrEmpty(Lyrics)) ||
            kind != PublicationKinds.Image && AllowDownload)
            return "These fields belong to another publication kind.";
        switch (kind)
        {
            case PublicationKinds.Poem:
                if (MediaIds.Length != 0 || string.IsNullOrWhiteSpace(Text) || !Plain(Text, 65536) ||
                    Encoding.UTF8.GetByteCount(Text) > 65536) return "A poem needs plain text, up to 64 KiB.";
                if (!Plain(Excerpt, 1000) || !string.IsNullOrEmpty(Excerpt) &&
                    (string.IsNullOrWhiteSpace(Excerpt) || !Text.Contains(Excerpt, StringComparison.Ordinal)))
                    return "Choose a passage of up to 1,000 characters from this poem.";
                break;
            case PublicationKinds.Image:
                if (MediaIds.Length == 0) return "Select at least one graphic.";
                break;
            case PublicationKinds.Track:
                if (MediaIds.Length > 1 || AudioId is null || AudioId == Guid.Empty || !Plain(Lyrics, 32000))
                    return "Select a track, at most one cover, and lyrics or a transcript of up to 32,000 characters.";
                break;
            default:
                return "Select a native medium.";
        }
        return null;
    }
}

/// <summary>
/// Versioned UTF-8 JSON stored on a validated release, with no script, markup or external asset URLs. Who made it and
/// its other details belong to the title (<see cref="WorkMetadata"/>).
/// </summary>
public sealed record NativeEdition(
    int SchemaVersion, string? Text, string Direction, string? Excerpt, NativeImage[] Images, int CoverIndex,
    bool AllowDownload, Guid? AudioId, string? Lyrics, int? DurationSeconds, int[]? Waveform, Guid? ClipAudioId, int? ClipStartSeconds, int? ClipDurationSeconds)
{
    public Guid[] MediaIds => Images.Select(i => i.Id).ToArray();

    public static NativeEdition Create(EditionInput input, NativeImage[] images,
        (int DurationSeconds, int[] Waveform)? audio = null, (int StartSeconds, int DurationSeconds)? clip = null) =>
        new(1, input.Text, input.Direction, input.Excerpt, images, input.CoverIndex, input.AllowDownload, input.AudioId, input.Lyrics,
            audio?.DurationSeconds, audio?.Waveform, input.ClipAudioId, clip?.StartSeconds, clip?.DurationSeconds);

    /// <summary>
    /// What a paid work shows before anyone buys it, beside its details: the passage and the sample that its publisher chose, and
    /// its cover. The text, the lyrics, the recording and the other images are left out.
    /// </summary>
    /// <param name="byCreator">
    /// Its creator sells it, and so gives away the first graphic of a set. One that the operator sells
    /// (<c>Commerce:Resources</c>) only shows it small.
    /// </param>
    public NativeEdition Unbought(bool byCreator) => this with
    {
        Text = null, Lyrics = null, AudioId = null, Waveform = null, AllowDownload = byCreator && FreeGraphic && AllowDownload,
        Images = Images.ElementAtOrDefault(CoverIndex) is { } cover ? [cover] : [], CoverIndex = 0,
        ClipAudioId = HasSample ? ClipAudioId : null,
        Excerpt = PublicExcerpt
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public bool FreeGraphic => Images.Length > 1 && CoverIndex == 0;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasSample => ClipAudioId is not null && ClipAudioId != AudioId &&
        ClipDurationSeconds is > 0 && DurationSeconds > ClipDurationSeconds;

    [System.Text.Json.Serialization.JsonIgnore]
    public string? PublicExcerpt => string.IsNullOrWhiteSpace(Excerpt) || Excerpt.Trim() == Text?.Trim() ? null : Excerpt;

    public string? SaleIssue(string kind) => kind switch
    {
        PublicationKinds.Image when !FreeGraphic =>
            "Put the free cover first and add at least one more graphic for buyers.",
        PublicationKinds.Track when !HasSample =>
            "Choose a free audio clip shorter than the recording.",
        PublicationKinds.Poem when Excerpt is { Length: > 0 } && PublicExcerpt is null =>
            "Shorten the excerpt or leave it blank to keep the complete poem for buyers.",
        _ => null
    };

    public string Serialize() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);

    public static NativeEdition? Read(string? nativeJson)
    {
        if (nativeJson is null) return null;
        try
        {
            var edition = JsonSerializer.Deserialize<NativeEdition>(nativeJson, JsonSerializerOptions.Web);
            return edition is { SchemaVersion: 1, Images: not null } ? edition : null;
        }
        catch (JsonException) { return null; }
    }
}
