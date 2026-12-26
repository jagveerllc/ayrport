using System.Net.Http.Headers;

namespace Ayrport.Api.Delivery;

/// <summary>A request's single byte range, both ends included.</summary>
public static class ByteRange
{
    /// <summary>Null for another unit, several ranges, or one outside the file: 416.</summary>
    public static (long Start, long End)? Parse(string value, long size)
    {
        if (size < 1 || !RangeHeaderValue.TryParse(value, out var parsed) ||
            !string.Equals(parsed.Unit, "bytes", StringComparison.OrdinalIgnoreCase) || parsed.Ranges.Count != 1)
            return null;
        var range = parsed.Ranges.Single();
        if (range.From is { } first)
            return first < size ? (first, Math.Min(range.To ?? size - 1, size - 1)) : null;
        return range.To is > 0 ? (Math.Max(0, size - range.To.Value), size - 1) : null;
    }
}
