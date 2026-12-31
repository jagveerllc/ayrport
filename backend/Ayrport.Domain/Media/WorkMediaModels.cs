namespace Ayrport.Domain.Media;

/// <summary>
/// What an image is for. A work has the cover of its file, one logo and an ordered gallery of illustrations and screenshots.
/// A collection has a cover that its owner sends.
/// </summary>
public enum WorkMediaKind { Logo, Illustration, Screenshot, Cover }

/// <summary>
/// An upload is <see cref="Pending"/> until the isolated processor takes it, then <see cref="Ready"/> (part of the
/// work's visible media) or <see cref="Failed"/> (never shown).
/// </summary>
public enum WorkMediaStatus { Pending, Processing, Ready, Failed }

/// <summary>The input formats the processor decodes, identified by magic bytes, never by a declared type.</summary>
public enum ImageFormat { Png, Jpeg, Webp, Svg, SvgAnim }

/// <summary>Which set of renditions an image gets: a logo's or a gallery image's.</summary>
public enum MediaProfile { Logo, Gallery, Svg }

public static class WorkMediaKinds
{
    public static bool IsSvg(this ImageFormat format) => format is ImageFormat.Svg or ImageFormat.SvgAnim;

    public static string ContentType(this ImageFormat format) => format.IsSvg() ? "image/svg+xml" : "image/webp";

    public static string Argument(this MediaProfile profile) => profile switch
    {
        MediaProfile.Svg => "svg",
        MediaProfile.Logo => "logo",
        _ => "gallery"
    };

    /// <summary>Its editors order it with others: everything but a logo and a cover.</summary>
    public static bool IsArranged(this WorkMediaKind kind) => kind is not (WorkMediaKind.Logo or WorkMediaKind.Cover);

    /// <summary>The wire name, as the API and the multipart <c>kind</c> field spell it. Nobody uploads the cover of a title.</summary>
    public static string ToWire(this WorkMediaKind kind) => kind switch
    {
        WorkMediaKind.Logo => "logo",
        WorkMediaKind.Illustration => "illustration",
        WorkMediaKind.Cover => "cover",
        _ => "screenshot"
    };

    public static bool TryParse(string? value, out WorkMediaKind kind)
    {
        switch (value)
        {
            case "logo": kind = WorkMediaKind.Logo; return true;
            case "illustration": kind = WorkMediaKind.Illustration; return true;
            case "screenshot": kind = WorkMediaKind.Screenshot; return true;
            default: kind = default; return false;
        }
    }

    public static MediaProfile Profile(this WorkMediaKind kind, ImageFormat? source = null) =>
        kind == WorkMediaKind.Logo ? MediaProfile.Logo :
        source?.IsSvg() == true ? MediaProfile.Svg : MediaProfile.Gallery;
}
