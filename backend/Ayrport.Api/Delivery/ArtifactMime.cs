using Microsoft.AspNetCore.StaticFiles;

namespace Ayrport.Api.Delivery;

internal static class ArtifactMime
{
    private static readonly FileExtensionContentTypeProvider Types = new()
    {
        Mappings = { [".vtt"] = "text/vtt", [".pck"] = "application/octet-stream" }
    };

    internal static string For(string path) =>
        Types.TryGetContentType(path, out var type) ? type : "application/octet-stream";
}
