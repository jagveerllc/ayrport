using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Format;
using ModelContextProtocol;

namespace Ayrport.Api.Mcp;

public sealed record WorkFile(string Path, string Content);

/// <summary>What Ayrport knows of a title whose contents list leaves it out.</summary>
/// <param name="Id">Of its versions.</param>
/// <param name="First">It has none yet.</param>
internal sealed record ListDefaults(Guid Id, bool First, string Title, string Description, string Maker);

/// <summary>The cover: a picture from the chat, or the one of the version before.</summary>
/// <param name="Kept">It is the one from before, and gives way to another one in the list.</param>
internal sealed record CoverPicture(byte[] Content, string? Alt, bool Kept = false);

/// <summary>
/// A work of text files from a chat. Only files that the tool's arguments hold: no path is resolved and no address fetched. The
/// isolated check reads the packed file like every other one.
/// </summary>
internal static class WorkFiles
{
    private const int MaxFiles = 96;
    private const int MaxBytes = 1024 * 1024;
    private const string Sdk = "ayrport.js";
    private static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };
    // A member that is there twice would otherwise come out only when something asks for it.
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };
    private static readonly byte[] SdkFile = ReadSdk();

    internal static void Check(WorkFile[] files)
    {
        if (files is not { Length: >= 1 and <= MaxFiles }) throw new McpException($"Include 1 to {MaxFiles} text files. For more, send an .ayr file.");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var path = file?.Path ?? "";
            if (PackagePath.Refusal(path) is { } refusal)
                throw new McpException(PackageRejections.Explain(refusal, PackagePath.Shown(path)));
            if (!paths.Add(path) || file!.Content == null || file.Content.Contains('\0') ||
                Path.GetExtension(path).ToLowerInvariant() is not (".html" or ".css" or ".js" or ".mjs" or ".json" or ".txt" or ".svg"))
                throw new McpException("Use unique relative paths and UTF-8 web files. For other files send an .ayr file.");
        }
        if (files.Sum(file => (long)Encoding.UTF8.GetByteCount(file.Content)) > MaxBytes)
            throw new McpException("Send an .ayr file for works larger than 1 MiB.");
    }

    /// <summary>
    /// The parts of the work: what was sent, with what its contents list lacks filled in where Ayrport knows it, the cover, and the
    /// SDK when a file loads <c>ayrport.js</c> without having it.
    /// </summary>
    internal static IReadOnlyList<AyrPart> Complete(WorkFile[] files, ListDefaults title, CoverPicture? cover)
    {
        Check(files);
        var parts = files.Where(file => file.Path != ArtifactProject.Contents)
            .Select(file => AyrPart.Of(file.Path, Encoding.UTF8.GetBytes(file.Content))).ToList();
        var list = Read(files.FirstOrDefault(file => file.Path == ArtifactProject.Contents)?.Content);
        list["id"] ??= title.Id.ToString("D");
        Describe(list, title);
        if (files.All(file => file.Path != Sdk) && files.Any(file => file.Content.Contains(Sdk, StringComparison.Ordinal)))
        {
            parts.Add(AyrPart.Of(Sdk, SdkFile));
            var about = list["files"] as JsonArray ?? [];
            if (about.All(one => (one as JsonObject)?["path"]?.ToString() != Sdk))
                about.Add(new JsonObject { ["path"] = Sdk, ["license"] = new JsonObject { ["spdx"] = "Apache-2.0" } });
            list["files"] = about.Parent is null ? about : about.DeepClone();
        }
        var named = list["cover"] as JsonObject;
        if (cover is not null && !(cover.Kept && named?["file"]?.ToString() is { } sent && files.Any(file => file.Path == sent)))
        {
            var name = "cover" + Ending(cover.Content);
            parts.Add(AyrPart.Of(name, cover.Content));
            var alt = cover.Kept ? named?["alt"]?.ToString() ?? cover.Alt : cover.Alt ?? named?["alt"]?.ToString();
            list["cover"] = new JsonObject { ["file"] = name, ["alt"] = alt ?? title.Title };
        }
        else if (named is null)
        {
            parts.Add(AyrPart.Of(PlainCover.Name, PlainCover.Draw(list["color"] is JsonValue value && value.TryGetValue<string>(out var color) ? color : null)));
            list["cover"] = new JsonObject { ["file"] = PlainCover.Name, ["alt"] = "A plain color." };
        }
        parts.Add(AyrPart.Of(ArtifactProject.Contents, Encoding.UTF8.GetBytes(list.ToJsonString(Readable))));
        return parts;
    }

    /// <summary>What a new project says of itself when the chat sent no <c>ayr.json</c>.</summary>
    internal static string Describe(string title, string maker)
    {
        var list = new JsonObject();
        Describe(list, new(default, First: true, title, "", maker));
        return list.ToJsonString(Readable);
    }

    private static void Describe(JsonObject list, ListDefaults title)
    {
        list["format"] ??= AyrFile.Format;
        // Only the first version has a number that nobody chose.
        if (title.First) list["version"] ??= "1.0.0";
        list["title"] ??= title.Title;
        list["description"] ??= title.Description.Length > 0 ? title.Description : title.Title;
        list["language"] ??= "en";
        list["creators"] ??= new JsonArray(new JsonObject { ["name"] = title.Maker });
        list["entry"] ??= "index.html";
        list["content"] ??= new JsonObject { ["audience"] = ContentRating.NotSaid, ["notes"] = new JsonArray() };
        list["accessibility"] ??= new JsonObject
        {
            ["features"] = new JsonArray("unknown"), ["hazards"] = new JsonArray("unknown"), ["controls"] = new JsonArray("unknown")
        };
    }

    private static JsonObject Read(string? sent)
    {
        try
        {
            return sent is null ? [] : JsonNode.Parse(sent, documentOptions: Strict) as JsonObject
                ?? throw new McpException("ayr.json is one JSON object.");
        }
        catch (Exception error) when (error is JsonException or ArgumentException) { throw new McpException($"ayr.json is no JSON: {error.Message}"); }
    }

    /// <summary>The check looks at the picture itself. This only gives it the name that its first bytes say.</summary>
    private static string Ending(ReadOnlySpan<byte> picture) =>
        picture is [0x89, 0x50, 0x4E, 0x47, ..] ? ".png" :
        picture is [0xFF, 0xD8, 0xFF, ..] ? ".jpg" :
        picture.Length > 12 && picture[..4].SequenceEqual("RIFF"u8) && picture[8..12].SequenceEqual("WEBP"u8) ? ".webp"
            : throw new McpException("A cover is a PNG, JPEG or WebP picture.");

    private static byte[] ReadSdk()
    {
        using var file = typeof(WorkFiles).Assembly.GetManifestResourceStream(Sdk)!;
        using var content = new MemoryStream();
        file.CopyTo(content);
        return content.ToArray();
    }
}
