namespace Ayrport.Domain.Media;

/// <summary>
/// What an image is for. A game has one logo and an ordered gallery of illustrations and screenshots. A collection has a
/// cover, which goes through the same processing.
/// </summary>
public enum GameMediaKind { Logo, Illustration, Screenshot, Cover }

/// <summary>
/// An upload is <see cref="Pending"/> until the isolated processor takes it, then <see cref="Ready"/> (part of the
/// game's visible media) or <see cref="Failed"/> (never shown).
/// </summary>
public enum GameMediaStatus { Pending, Processing, Ready, Failed }

/// <summary>The input formats the processor decodes, identified by magic bytes, never by a declared type.</summary>
public enum ImageFormat { Png, Jpeg, Webp, Svg, SvgAnim }

/// <summary>Which set of renditions an image gets: a logo's or a gallery image's.</summary>
public enum MediaProfile { Logo, Gallery, Svg }

public static class GameMediaKinds
{
    public static bool IsSvg(this ImageFormat format) => format is ImageFormat.Svg or ImageFormat.SvgAnim;

    public static string ContentType(this ImageFormat format) => format.IsSvg() ? "image/svg+xml" : "image/webp";

    public static string Argument(this MediaProfile profile) => profile switch
    {
        MediaProfile.Svg => "svg",
        MediaProfile.Logo => "logo",
        _ => "gallery"
    };

    /// <summary>The wire name, as the API and the multipart <c>kind</c> field spell it. No title has a cover of its own.</summary>
    public static string ToWire(this GameMediaKind kind) => kind switch
    {
        GameMediaKind.Logo => "logo",
        GameMediaKind.Illustration => "illustration",
        GameMediaKind.Cover => "cover",
        _ => "screenshot"
    };

    public static bool TryParse(string? value, out GameMediaKind kind)
    {
        switch (value)
        {
            case "logo": kind = GameMediaKind.Logo; return true;
            case "illustration": kind = GameMediaKind.Illustration; return true;
            case "screenshot": kind = GameMediaKind.Screenshot; return true;
            default: kind = default; return false;
        }
    }

    public static MediaProfile Profile(this GameMediaKind kind, ImageFormat? source = null) =>
        kind == GameMediaKind.Logo ? MediaProfile.Logo :
        source?.IsSvg() == true ? MediaProfile.Svg : MediaProfile.Gallery;
}
