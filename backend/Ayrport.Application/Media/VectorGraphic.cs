using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Ayrport.Domain.Media;

namespace Ayrport.Application.Media;

/// <summary>
/// The supported SVG subset for artwork. Build a fresh document using only supported elements and values.
/// Use this same reader before storing an upload, before rendering posters, and on the isolated worker's output.
/// No CSS, links, external resources, arbitrary animation targets or event timing.
/// </summary>
public sealed partial class VectorGraphic
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly char[] Separators = [' ', ',', '\t', '\n', '\r'];
    private readonly HashSet<string> gradients = new(StringComparer.Ordinal);
    private readonly HashSet<string> paints = new(StringComparer.Ordinal);
    private readonly XElement root = new(Svg + "svg");
    private int animations;
    private int shapes;
    private int gradientStops;
    private int coordinates;

    public ImageHeader Header { get; private set; } = null!;
    public byte[] Canonical { get; private set; } = null!;

    private VectorGraphic() { }

    public static bool LooksLikeXml(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(Encoding.UTF8.Preamble)) data = data[Encoding.UTF8.Preamble.Length..];
        return data.TrimStart(" \t\r\n"u8).StartsWith("<"u8);
    }

    public static VectorGraphic Read(ReadOnlySpan<byte> data)
    {
        if (data.Length > WorkMediaLimits.MaxSvgBytes) throw TooLarge();
        var graphic = new VectorGraphic();
        var bytes = data.StartsWith(Encoding.UTF8.Preamble) ? data[Encoding.UTF8.Preamble.Length..] : data;
        try
        {
            using var reader = XmlReader.Create(new StringReader(Utf8.GetString(bytes)), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreWhitespace = true,
                MaxCharactersInDocument = WorkMediaLimits.MaxSvgBytes
            });
            graphic.Build(reader);
        }
        catch (Exception e) when (e is XmlException or DecoderFallbackException)
        {
            throw Invalid("Use well-formed UTF-8 SVG without document types or external entities.");
        }
        graphic.SetDimensions(data.Length);
        graphic.Canonical = Utf8.GetBytes(graphic.root.ToString(SaveOptions.DisableFormatting));
        if (graphic.Canonical.Length > WorkMediaLimits.MaxSvgBytes) throw TooLarge();
        return graphic;
    }

    /// <summary>The rasterizer sees only base geometry. Posters never need a clock or external fonts.</summary>
    public string Poster()
    {
        var copy = new XElement(root);
        copy.Descendants().Where(e => e.Name.LocalName is "animate" or "animateTransform" or "title" or "desc")
            .Remove();
        return copy.ToString(SaveOptions.DisableFormatting);
    }

    private void Build(XmlReader reader)
    {
        int nodes = 0, textLength = 0;
        XElement? parent = null;
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.XmlDeclaration:
                    break;
                case XmlNodeType.Element:
                    if (++nodes > 4096 || reader.Depth >= 32 || reader.AttributeCount > 32)
                        throw Invalid("Simplify the SVG to at most 4,096 elements, 32 levels and 32 attributes per element.");
                    textLength = 0;
                    var tag = reader.Name;
                    if (reader.NamespaceURI != Svg.NamespaceName || !AllowedChild(parent?.Name.LocalName, tag))
                        throw Invalid("Use a standard SVG drawing with basic shapes, groups, gradients and simple animations.");
                    var element = parent is null ? root : new XElement(Svg + tag);
                    while (reader.MoveToNextAttribute())
                    {
                        if (reader.Name == "xmlns" && tag == "svg") continue;
                        if (reader.NamespaceURI.Length != 0 || reader.Name.Length > 32 || reader.Value.Length > 65536)
                            throw Invalid();
                        element.Add(new XAttribute(reader.Name, reader.Value.Trim()));
                    }
                    reader.MoveToElement();
                    Validate(element);
                    parent?.Add(element);
                    if (!reader.IsEmptyElement) parent = element;
                    break;
                case XmlNodeType.EndElement:
                    parent = parent!.Parent;
                    break;
                case XmlNodeType.Text when parent?.Name.LocalName is "title" or "desc":
                    if ((textLength += reader.Value.Length) > 2048) throw Invalid();
                    parent.Add(reader.Value);
                    break;
                default:
                    throw Invalid();
            }
        }
        if (shapes == 0 || !paints.IsSubsetOf(gradients))
            throw Invalid("Include a shape and define every referenced gradient in the same SVG.");
    }

    private static bool AllowedChild(string? parent, string tag) => parent switch
    {
        null => tag == "svg",
        "defs" => tag is "linearGradient" or "radialGradient",
        "linearGradient" or "radialGradient" => tag == "stop",
        "svg" or "g" => tag is "title" or "desc" or "defs" or "g" or "rect" or "circle" or "ellipse"
            or "line" or "path" or "polygon" or "polyline" || parent == "g" && IsAnimation(tag),
        "rect" or "circle" or "ellipse" or "line" or "path" or "polygon" or "polyline" =>
            tag is "title" or "desc" || IsAnimation(tag),
        _ => false
    };

    private static bool IsAnimation(string tag) => tag is "animate" or "animateTransform";

    private void Validate(XElement element)
    {
        var tag = element.Name.LocalName;
        if (IsAnimation(tag))
        {
            if (++animations > 256 || !ValidAnimation(element))
                throw Invalid("Use up to 256 numeric, colour or transform animations with clock-based timing.");
            return;
        }
        if (tag == "stop" && ++gradientStops > 256)
            throw Invalid("Use up to 256 gradient stops in the drawing.");
        if (tag is "linearGradient" or "radialGradient")
        {
            var id = (string?)element.Attribute("id");
            if (id is null || !Id().IsMatch(id) || !gradients.Add(id)) throw Invalid();
        }
        if (tag is "rect" or "circle" or "ellipse" or "line" or "path" or "polygon" or "polyline") shapes++;
        foreach (var a in element.Attributes())
        {
            var key = a.Name.LocalName;
            var value = a.Value;
            var valid = (tag, key) switch
            {
                ("svg", "width" or "height" or "viewBox") => true, // Checked together in SetDimensions.
                ("svg", "version") => value is "1.0" or "1.1" or "2.0",
                ("svg", "preserveAspectRatio") => value is "none" or "xMidYMid" or "xMidYMid meet" or "xMidYMid slice",
                ("linearGradient" or "radialGradient", "id") => true,
                ("linearGradient" or "radialGradient", "gradientUnits") => value is "userSpaceOnUse" or "objectBoundingBox",
                ("linearGradient" or "radialGradient", "gradientTransform") => Transforms(value),
                ("linearGradient", "x1" or "y1" or "x2" or "y2") => Length(value),
                ("radialGradient", "cx" or "cy" or "fx" or "fy" or "r") => Length(value),
                ("stop", "offset" or "stop-opacity") => Opacity(value),
                ("stop", "stop-color") => Colour().IsMatch(value),
                ("title" or "desc" or "defs" or "linearGradient" or "radialGradient" or "stop", _) => false,
                ("path", "d") => PathData(value),
                ("polygon" or "polyline", "points") => Numbers(value) is { Length: >= 4 and <= 8192 } points &&
                    points.Length % 2 == 0 && (coordinates += points.Length) <= 65536,
                ("rect", "x" or "y" or "width" or "height") => Length(value),
                ("circle" or "ellipse", "cx" or "cy") => Length(value),
                ("circle", "r") or ("rect" or "ellipse", "rx" or "ry") => Length(value),
                ("line", "x1" or "y1" or "x2" or "y2") => Length(value),
                (_, "transform") => Transforms(value),
                (_, "fill" or "stroke") => Paint(value),
                (_, "opacity" or "stroke-opacity" or "fill-opacity") => Opacity(value),
                (_, "fill-rule") => value is "evenodd" or "nonzero",
                (_, "stroke-linecap") => value is "butt" or "round" or "square",
                (_, "stroke-linejoin") => value is "round" or "bevel" or "miter",
                (_, "stroke-width") => Number(value) is >= 0 and <= 4096,
                _ => false
            };
            if (!valid) throw Invalid();
        }
    }

    private void SetDimensions(int length)
    {
        var box = (string?)root.Attribute("viewBox");
        var bounds = box is null ? null : Numbers(box);
        if (box is not null && (bounds is not { Length: 4 } || bounds[2] < .01 || bounds[3] < .01)) throw Invalid();
        int Side(string name, int index)
        {
            var value = (string?)root.Attribute(name);
            var side = value is null ? Math.Ceiling(bounds?[index] ?? 0)
                : Number(value.EndsWith("px", StringComparison.Ordinal) ? value[..^2] : value);
            if (!(side >= 1 && side == Math.Truncate(side)))
                throw Invalid("Set a positive width and height in pixels or supply a viewBox.");
            return (int)side;
        }
        int width = Side("width", 2), height = Side("height", 3);
        ImageHeaderInspector.CheckDimensions(width, height, MediaProfile.Svg);
        root.SetAttributeValue("width", width);
        root.SetAttributeValue("height", height);
        if (box is null) root.SetAttributeValue("viewBox", $"0 0 {width} {height}");
        Header = new(animations == 0 ? ImageFormat.Svg : ImageFormat.SvgAnim, width, height, length);
    }

    private static bool ValidAnimation(XElement element)
    {
        string? Get(string name) => (string?)element.Attribute(name);
        if (element.Attributes().Any(a => a.Name.LocalName is not ("attributeName" or "type" or "from" or "to"
            or "values" or "dur" or "begin" or "repeatCount" or "calcMode" or "keyTimes" or "fill"))) return false;
        var target = Get("attributeName");
        var transform = element.Name.LocalName == "animateTransform";
        if (transform != (target == "transform") || transform != (Get("type") != null)) return false;
        if (Get("dur") is not { } dur || !(Seconds(dur) is >= .05 and <= 3600) ||
            Get("begin") is { } begin && !(Seconds(begin) is >= -3600 and <= 3600) ||
            Get("repeatCount") is { } repeat && repeat != "indefinite" && !(Number(repeat) > 0) ||
            Get("calcMode") is not (null or "linear" or "discrete") ||
            Get("fill") is not (null or "remove" or "freeze")) return false;
        string[] values;
        if (Get("values") is { } list && Get("from") is null && Get("to") is null)
            values = list.Split(';', StringSplitOptions.TrimEntries);
        else if (Get("values") is null && Get("from") is { } from && Get("to") is { } to)
            values = [from, to];
        else return false;
        if (values.Length is < 2 or > 64) return false;
        if (Get("keyTimes") is { } times)
        {
            var keys = times.Split(';').Select(Number).ToArray();
            if (keys.Length != values.Length || keys[0] != 0 || keys[^1] != 1 ||
                keys.Any(double.IsNaN) || !keys.SequenceEqual(keys.Order())) return false;
        }
        return values.All(value => target switch
        {
            "transform" => Transform(Get("type")!, value),
            "fill" or "stroke" => Colour().IsMatch(value),
            "opacity" or "stroke-opacity" or "fill-opacity" => Opacity(value),
            "cx" or "cy" or "x" or "y" or "rx" or "ry" or "r" => Length(value),
            _ => false
        });
    }

    private bool Paint(string value)
    {
        if (value.StartsWith("url(#", StringComparison.Ordinal) && value.EndsWith(')') && Id().IsMatch(value[5..^1]))
        {
            paints.Add(value[5..^1]);
            return true;
        }
        return Colour().IsMatch(value);
    }

    private static bool Transforms(string value)
    {
        var list = value.Split(')', StringSplitOptions.TrimEntries);
        if (list.Length is < 2 or > 9 || list[^1] != "") return false;
        foreach (var term in list[..^1])
        {
            int start = term.IndexOf('(');
            if (start <= 0 || !Transform(term[..start].TrimStart(',', ' '), term[(start + 1)..])) return false;
        }
        return true;
    }

    private static bool Transform(string name, string value)
    {
        var args = Numbers(value);
        return name switch
        {
            "translate" => args.Length is 1 or 2,
            "rotate" => args.Length is 1 or 3,
            "scale" => args.Length is 1 or 2 && args.All(x => Math.Abs(x) <= 100),
            _ => false
        };
    }

    private bool PathData(string value)
    {
        if (value.Length < 2 || value[0] is not ('M' or 'm')) return false;
        int cursor = 0, count = 0, arity = 0, arguments = 0;
        bool Complete() => arity == 0 || arguments > 0 && arguments % arity == 0;
        foreach (var token in PathTokens().EnumerateMatches(value))
        {
            if (token.Index != cursor) return false;
            var first = value[cursor];
            if (char.IsAsciiLetter(first))
            {
                if (!Complete()) return false;
                arguments = 0;
                arity = char.ToUpperInvariant(first) switch
                {
                    'Z' => 0, 'H' or 'V' => 1, 'M' or 'L' or 'T' => 2, 'Q' or 'S' => 4, 'C' => 6, 'A' => 7,
                    _ => throw Invalid()
                };
            }
            else if (char.IsAsciiDigit(first) || first is '+' or '-' or '.')
            {
                if (arity == 0 || ++count > 8192 || ++coordinates > 65536 ||
                    double.IsNaN(Number(value.Substring(cursor, token.Length)))) return false;
                arguments++;
            }
            cursor += token.Length;
        }
        return cursor == value.Length && Complete();
    }

    private static double Seconds(string value) => value.EndsWith("ms", StringComparison.Ordinal)
        ? Number(value[..^2]) / 1000 : value.EndsWith('s') ? Number(value[..^1]) : double.NaN;
    private static bool Length(string value) => !double.IsNaN(Number(value.EndsWith('%') ? value[..^1] : value));
    private static bool Opacity(string value) => value.EndsWith('%')
        ? Number(value[..^1]) is >= 0 and <= 100 : Number(value) is >= 0 and <= 1;
    private static double[] Numbers(string value)
    {
        var numbers = value.Split(Separators, StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();
        return numbers.Any(double.IsNaN) ? [] : numbers;
    }

    private static double Number(string value) => value.Length <= 32 &&
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) &&
        result is >= -100000 and <= 100000 ? result : double.NaN;

    [GeneratedRegex(@"\A[a-zA-Z_][a-zA-Z0-9_-]{0,63}\z")]
    private static partial Regex Id();

    [GeneratedRegex(@"\A(?:#(?:[a-fA-F0-9]{3,4}|[a-fA-F0-9]{6}|[a-fA-F0-9]{8})|[a-zA-Z]{1,24})\z")]
    private static partial Regex Colour();

    [GeneratedRegex(@"[MmLlHhVvQqTtCcSsAaZz]|[ ,\t\r\n]+|[-+]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?")]
    private static partial Regex PathTokens();

    private static MediaRejectedException TooLarge() =>
        new(MediaRejectedException.TooLarge, $"SVG graphics can be at most {WorkMediaLimits.MaxSvgBytes / 1024} KiB.");
    private static MediaRejectedException Invalid(string message =
        "Use self-contained SVG shapes and gradients without scripts, CSS, linked resources or unsupported attributes.") =>
        new(MediaRejectedException.Invalid, message);
}
