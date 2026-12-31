namespace Ayrport.Format;

/// <summary>The media types of files, as the format's own packer gives them.</summary>
public static class AyrTypes
{
    private static readonly Dictionary<string, string> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        ["html"] = "text/html", ["htm"] = "text/html", ["js"] = "text/javascript", ["mjs"] = "text/javascript",
        ["css"] = "text/css", ["json"] = "application/json", ["map"] = "application/json", ["xml"] = "application/xml",
        ["txt"] = "text/plain", ["md"] = "text/markdown", ["csv"] = "text/csv", ["vtt"] = "text/vtt",
        ["wasm"] = "application/wasm", ["pdf"] = "application/pdf", ["svg"] = "image/svg+xml", ["png"] = "image/png",
        ["jpg"] = "image/jpeg", ["jpeg"] = "image/jpeg", ["gif"] = "image/gif", ["webp"] = "image/webp",
        ["avif"] = "image/avif", ["ico"] = "image/x-icon", ["mp3"] = "audio/mpeg", ["wav"] = "audio/wav",
        ["ogg"] = "audio/ogg", ["oga"] = "audio/ogg", ["opus"] = "audio/ogg", ["m4a"] = "audio/mp4", ["weba"] = "audio/webm",
        ["webm"] = "video/webm", ["ogv"] = "video/ogg", ["mp4"] = "video/mp4", ["m4v"] = "video/mp4", ["woff"] = "font/woff",
        ["woff2"] = "font/woff2", ["ttf"] = "font/ttf", ["otf"] = "font/otf", ["gltf"] = "model/gltf+json",
        ["glb"] = "model/gltf-binary",
    };

    public static string Of(string name) =>
        ByExtension.GetValueOrDefault(Path.GetExtension(name).TrimStart('.'), "application/octet-stream");

    /// <summary>
    /// Whether compressing a file of this type gains nothing, so that it is stored (ZIP-4). Sounds and films have to be (ZIP-3).
    /// </summary>
    public static bool IsCompressed(string type) =>
        type.StartsWith("audio/", StringComparison.Ordinal) || type.StartsWith("video/", StringComparison.Ordinal) ||
        type is "image/png" or "image/apng" or "image/jpeg" or "image/gif" or "image/webp" or "image/avif" or "font/woff" or
            "font/woff2" or "application/zip" or "application/gzip" or "application/x-7z-compressed";
}
