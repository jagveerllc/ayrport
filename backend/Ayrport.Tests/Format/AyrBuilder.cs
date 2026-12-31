using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Format;

namespace Ayrport.Tests.Format;

/// <summary>
/// Writes <c>.ayr</c> files for tests: right ones, unless the test says otherwise. .NET's own ZIP writer refuses some of
/// the names and contents that a test needs.
/// </summary>
internal static class AyrBuilder
{
    public const string Page = "<!doctype html><title>A work</title>";

    /// <summary>A file with this contents list and these entries, in this order.</summary>
    /// <param name="deflated">What an entry has as its Deflate data. Without it, or where it gives null, it is stored.</param>
    public static MemoryStream Build(JsonNode list, IEnumerable<(string Name, byte[] Data)> entries,
        Func<string, byte[], byte[]?>? deflated = null)
    {
        var file = new MemoryStream();
        var directory = new MemoryStream();
        using var output = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
        using var records = new BinaryWriter(directory);
        (string Name, byte[] Data)[] first =
            [("mimetype", "application/vnd.ayrport.ayr+zip"u8.ToArray()), ("ayr.json", Encoding.UTF8.GetBytes(list.ToJsonString()))];
        ushort count = 0;
        foreach (var (name, data) in first.Concat(entries))
        {
            var packed = count++ < first.Length ? null : deflated?.Invoke(name, data);
            var nameBytes = Encoding.UTF8.GetBytes(name);
            var at = (uint)file.Position;

            // What both headers have in common, from the version to the length of the extra field.
            using var common = new MemoryStream();
            using (var fields = new BinaryWriter(common, Encoding.UTF8, leaveOpen: true))
            {
                fields.Write((ushort)20);
                fields.Write((ushort)0x0800); // the name is UTF-8
                fields.Write((ushort)(packed is null ? 0 : 8));
                fields.Write(0x00210000); // 1 January 1980
                fields.Write(Crc32.Of(data));
                fields.Write((packed ?? data).Length);
                fields.Write(data.Length);
                fields.Write((ushort)nameBytes.Length);
                fields.Write((ushort)0);
            }
            output.Write("PK\u0003\u0004"u8);
            output.Write(common.ToArray());
            output.Write(nameBytes);
            output.Write(packed ?? data);

            records.Write("PK\u0001\u0002"u8);
            records.Write((ushort)20);
            records.Write(common.ToArray());
            records.Write(new byte[10]); // no comment, one disk, no attributes
            records.Write(at);
            records.Write(nameBytes);
        }
        var start = (uint)file.Position;
        output.Write(directory.ToArray());
        output.Write("PK\u0005\u0006"u8);
        output.Write(0);
        output.Write(count);
        output.Write(count);
        output.Write((uint)directory.Length);
        output.Write(start);
        output.Write((ushort)0);
        output.Flush();
        file.Position = 0;
        return file;
    }

    public static byte[] Deflate(byte[] data)
    {
        // For no data at all, .NET writes nothing. This is an empty block.
        if (data.Length == 0)
            return [3, 0];
        using var packed = new MemoryStream();
        using (var deflate = new DeflateStream(packed, CompressionLevel.Optimal))
            deflate.Write(data);
        return packed.ToArray();
    }

    /// <summary>A small work with these files beside its page and its cover, and a list that fits them.</summary>
    public static MemoryStream Work(IEnumerable<(string Name, byte[] Data)> files,
        Func<string, byte[], byte[]?>? deflated = null, Action<JsonNode>? change = null,
        IEnumerable<(string Name, byte[] Data)>? unlisted = null)
    {
        (string Name, byte[] Data)[] all =
            [("index.html", Encoding.UTF8.GetBytes(Page)), ("cover.png", [1, 2, 3]), .. files];
        var list = JsonSerializer.SerializeToNode(new
        {
            format = "1.0",
            id = "3b1f8a52-7c4e-4d0a-9f26-5e8c1a7d4b90",
            version = "1.0.0",
            title = "A work",
            description = "What it is.",
            language = "en",
            creators = new[] { new { name = "Mara Example" } },
            cover = new { file = "cover.png", alt = "A white circle on black" },
            entry = "index.html",
            content = new { audience = "everyone", notes = Array.Empty<string>() },
            accessibility = new { features = new[] { "none" }, hazards = new[] { "none" }, controls = new[] { "unknown" } },
            files = all.Select(file => new
            {
                path = file.Name,
                type = Path.GetExtension(file.Name) switch { ".html" => "text/html", ".png" => "image/png", _ => "text/plain" },
                size = file.Data.Length,
                sha256 = Sha256(file.Data),
            }),
        })!;
        change?.Invoke(list);
        return Build(list, all.Concat(unlisted ?? []), deflated);
    }

    public static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
}
