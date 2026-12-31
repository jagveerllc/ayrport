using System.Net.Http.Headers;

namespace Ayrport.Api.Delivery;

/// <summary>A request's single byte range, both ends included.</summary>
public static class ByteRange
{
    /// <summary>
    /// The part of a file that the request asks for, or null for all of it. False when the file has no such part: the answer
    /// is then complete (416).
    /// </summary>
    public static bool TryRead(HttpContext http, string etag, long size, out (long Start, long End)? range)
    {
        http.Response.Headers.ETag = etag;
        // Files are immutable and have a strong digest validator. We do not emit a
        // Last-Modified validator, so dates, weak tags and stale tags require a full body.
        var ifRange = http.Request.Headers.IfRange.ToString();
        var wanted = ifRange.Length > 0 && !string.Equals(ifRange, etag, StringComparison.Ordinal)
            ? "" : http.Request.Headers.Range.ToString();
        range = wanted.Length > 0 ? Parse(wanted, size) : null;
        if (wanted.Length == 0 || range is not null) return true;
        http.Response.Headers.ContentRange = $"bytes */{size}";
        http.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
        return false;
    }

    /// <summary>The headers of the file or of the part. Returns where to start and how much to send.</summary>
    public static (long Start, long Bytes) Describe(HttpResponse response, string mime, long size, (long Start, long End)? range)
    {
        var (start, end) = range ?? (0, size - 1);
        response.StatusCode = range is null ? StatusCodes.Status200OK : StatusCodes.Status206PartialContent;
        response.ContentType = mime;
        response.ContentLength = end - start + 1;
        response.Headers.AcceptRanges = "bytes";
        if (range is not null) response.Headers.ContentRange = $"bytes {start}-{end}/{size}";
        return (start, end - start + 1);
    }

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
