using Jagveer.Platform.Contracts.Problems;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// Reads a game media upload: <c>multipart/form-data</c> with the image in a part named <c>file</c> and the
/// fields <c>kind</c>, <c>altText</c> and <c>caption</c>. It never accepts more than the image cap plus a little
/// for the form: the request body limit is set to that before anything is read. As the sibling products' upload
/// helper does.
/// </summary>
internal static class MediaUploadForm
{
    /// <summary>Room for the multipart boundaries, part headers and the text fields.</summary>
    public const long FormOverheadBytes = 64 * 1024;
    private const int MaxOriginLength = 256 * (36 + 1) - 1; // UUIDs separated by commas

    public sealed record Upload(string? Kind, string? AltText, string? Caption, byte[] Content, Guid[] AssetVersionIds);

    public sealed class TooLargeException : Exception;

    /// <exception cref="TooLargeException">The file is over <paramref name="maxBytes"/>.</exception>
    /// <exception cref="ArgumentException">Not a multipart form, malformed, or without a <c>file</c> part.</exception>
    public static async Task<Upload> ReadAsync(HttpRequest request, long maxBytes, CancellationToken ct)
    {
        if (!request.HasFormContentType)
            throw new RuleException(400, "Send the file as multipart/form-data, in a part named 'file'.");
        var limit = maxBytes + FormOverheadBytes;
        if (request.ContentLength > limit)
            throw new TooLargeException();
        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodySize)
            bodySize.MaxRequestBodySize = limit;
        request.HttpContext.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions
        {
            MultipartBodyLengthLimit = limit,
            ValueCountLimit = 8,
            ValueLengthLimit = 12 * 1024
        }));

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(ct);
        }
        catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            throw new TooLargeException();
        }
        catch (InvalidDataException error) when (error.Message.StartsWith("Multipart body length limit",
            StringComparison.Ordinal))
        {
            // The body went past the limit while streaming (no Content-Length, or a false one).
            throw new TooLargeException();
        }
        catch (InvalidDataException error)
        {
            throw new RuleException(400, $"The form couldn't be read: {error.Message}");
        }

        if (form.Files.Count != 1 || form.Files.GetFile("file") is not { } file)
            throw new RuleException(400, "The form needs exactly one file, in a part named 'file'.");
        if (file.Length > maxBytes)
            throw new TooLargeException();
        var origins = form.TryGetValue("assetVersionIds", out var field) ? ReadOrigins(field) : [];
        var content = new byte[file.Length];
        await using (var stream = file.OpenReadStream())
            await stream.ReadExactlyAsync(content, ct);
        return new Upload(Field(form, "kind"), Field(form, "altText"), Field(form, "caption"), content, origins);
    }

    // Artwork uses a multipart field. Raw recording uploads use the same CSV format in a header.
    public static Guid[] ReadOrigins(StringValues field)
    {
        if (field.Count != 1 || field[0] is not { Length: > 0 and <= MaxOriginLength } csv)
            throw new RuleException(400, "Send at most 256 asset version IDs in one field.");
        var origins = new HashSet<Guid>();
        foreach (var part in csv.Split(','))
        {
            if (!Guid.TryParseExact(part, "D", out var id) || id == Guid.Empty)
                throw new RuleException(400, "Send asset version IDs separated by commas.");
            origins.Add(id);
        }
        return [.. origins];
    }

    private static string? Field(IFormCollection form, string name) =>
        form.TryGetValue(name, out var values) && values.Count == 1 ? values[0] : null;
}
