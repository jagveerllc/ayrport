using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ayrport.Format;

/// <summary>A file of a work that isn't packed yet, with its name inside the work.</summary>
public sealed record AyrPart(string Name, Func<CancellationToken, Task<Stream>> OpenAsync)
{
    public static AyrPart Of(string name, byte[] content) => new(name, _ => Task.FromResult<Stream>(new MemoryStream(content)));
}

/// <summary>Makes an <c>.ayr</c> file from the files of a work.</summary>
public static class AyrPack
{
    private const string ContentsName = "ayr.json", SourceFolder = "source/", SourceName = "source/source.json";

    private static readonly JsonSerializerOptions Readable = new()
        { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Packs a work. One of <paramref name="files"/> is its <c>ayr.json</c>, in which only what a program knows better than a
    /// person is filled in: the format, the size, the SHA-256 and the type of every file, and "unknown" where the maker said
    /// nothing about access or the audience. The list of a source part gets the same. A list that was complete stays as it is.
    /// </summary>
    /// <param name="to">Empty, readable, with a position that can be set. It stays the caller's.</param>
    /// <exception cref="AyrException">The files don't make a right one.</exception>
    public static async Task<AyrFile> WriteAsync(IReadOnlyCollection<AyrPart> files, Stream to, AyrLimits? limits = null,
        CancellationToken ct = default)
    {
        var names = files.Select(file => file.Name).ToHashSet(StringComparer.Ordinal);
        if (names.Count != files.Count)
            throw AyrException.Refuse("ZIP-14", "Two files have the same name.");
        var (list, before) = await ListAsync(files, ContentsName, "ZIP-2", "LIST-1", ct);
        list["format"] ??= AyrFile.Format;
        list["content"] ??= new JsonObject { ["audience"] = "unknown", ["notes"] = new JsonArray() };
        list["accessibility"] ??= new JsonObject();
        if (list["accessibility"] is JsonObject access)
            foreach (var member in new[] { "features", "hazards", "controls" }) access[member] ??= new JsonArray("unknown");

        var works = files.Where(file => file.Name != ContentsName && !IsUnlisted(file.Name)).OrderBy(file => file.Name, StringComparer.Ordinal).ToArray();
        var sources = files.Where(file => file.Name.StartsWith(SourceFolder, StringComparison.Ordinal) && file.Name != SourceName)
            .OrderBy(file => file.Name, StringComparer.Ordinal).ToArray();
        byte[]? source = null;
        if (sources.Length > 0 || names.Contains(SourceName))
        {
            var (made, was) = await ListAsync(files, SourceName, "SRC-1", "SRC-1", ct);
            made["files"] = await EntriesAsync(made, sources, SourceFolder.Length, types: false, ct);
            source = Bytes(made, was);
            var named = list["source"] as JsonObject ?? [];
            named["sha256"] = Convert.ToHexStringLower(SHA256.HashData(source));
            list["source"] = named;
        }
        list["files"] = await EntriesAsync(list, works, 0, types: true, ct);

        var writer = new AyrWriter(to);
        await writer.AddAsync("mimetype", new MemoryStream(Encoding.ASCII.GetBytes(AyrFile.MediaType)), stored: true, ct);
        await writer.AddAsync(ContentsName, new MemoryStream(Bytes(list, before)), stored: true, ct);
        foreach (var file in works)
            await AddAsync(file, AyrTypes.IsCompressed(TypeOf(list, file.Name)));
        if (source is not null)
        {
            await writer.AddAsync(SourceName, new MemoryStream(source), stored: false, ct);
            foreach (var file in sources) await AddAsync(file, AyrTypes.IsCompressed(AyrTypes.Of(file.Name)));
        }
        await writer.FinishAsync(ct);
        return await AyrFile.OpenAsync(to, limits, ct);

        async Task AddAsync(AyrPart file, bool stored)
        {
            await using var content = await file.OpenAsync(ct);
            await writer.AddAsync(file.Name, content, stored, ct);
        }
    }

    /// <summary>
    /// The same version without its source part and <c>META-INF/</c> (SRC-3): the same <c>ayr.json</c>, so the same fingerprint.
    /// Nothing is unpacked for it.
    /// </summary>
    /// <param name="to">Empty, with a position that can be set.</param>
    public static async Task WriteWithoutSourceAsync(AyrFile file, Stream from, Stream to, CancellationToken ct = default)
    {
        var writer = new AyrWriter(to);
        foreach (var entry in file.All.Where(entry => !IsUnlisted(entry.Name)))
            await writer.CopyAsync(entry, from, ct);
        await writer.FinishAsync(ct);
    }

    private static bool IsUnlisted(string name) =>
        name.StartsWith(SourceFolder, StringComparison.Ordinal) || name.StartsWith("META-INF/", StringComparison.Ordinal);

    /// <summary>A list that can be changed, and its bytes.</summary>
    private static async Task<(JsonObject List, byte[] Bytes)> ListAsync(IEnumerable<AyrPart> files, string name, string missing, string rule,
        CancellationToken ct)
    {
        if (files.FirstOrDefault(file => file.Name == name) is not { } list)
            throw AyrException.Refuse(missing, $"There is no {name}.", name);
        await using var content = await list.OpenAsync(ct);
        using var json = new MemoryStream();
        var buffer = new byte[64 * 1024];
        for (int read; (read = await content.ReadAsync(buffer, ct)) > 0;)
        {
            if (json.Length + read > StrictJson.MaxBytes) throw AyrException.Refuse(rule, "The list is larger than 1 MiB.", name);
            json.Write(buffer, 0, read);
        }
        var bytes = json.ToArray();
        return (JsonObject.Create(StrictJson.Parse(bytes, rule, name))!, bytes);
    }

    /// <summary>What the list says about each file, with its size and SHA-256 now.</summary>
    private static async Task<JsonArray> EntriesAsync(JsonObject list, IEnumerable<AyrPart> files, int prefix, bool types,
        CancellationToken ct)
    {
        var before = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var item in (list["files"] as JsonArray ?? []).OfType<JsonObject>())
            if (item["path"] is JsonValue path && path.TryGetValue<string>(out var name)) before[name] = item;
        // In the order in which the maker listed them, and then the others.
        var order = before.Keys.Select((name, at) => (name, at)).ToDictionary(item => item.name, item => item.at);
        var entries = new JsonArray();
        foreach (var file in files.OrderBy(file => order.GetValueOrDefault(file.Name[prefix..], int.MaxValue)))
        {
            var name = file.Name[prefix..];
            var entry = before.GetValueOrDefault(name)?.DeepClone().AsObject() ?? new JsonObject { ["path"] = name };
            if (types) entry["type"] ??= AyrTypes.Of(name);
            await using var content = await file.OpenAsync(ct);
            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long size = 0;
            for (int read; (read = await content.ReadAsync(buffer, ct)) > 0; size += read) sha256.AppendData(buffer, 0, read);
            entry["size"] = size;
            entry["sha256"] = Convert.ToHexStringLower(sha256.GetHashAndReset());
            entries.Add((JsonNode)entry);
        }
        return entries;
    }

    private static string TypeOf(JsonObject list, string name) =>
        list["files"]!.AsArray().First(file => (string?)file!["path"] == name)!["type"] is JsonValue type &&
        type.TryGetValue<string>(out var text) ? text : "";

    /// <summary>The list as bytes. One that was complete before stays as it is, so that its fingerprint does too.</summary>
    private static byte[] Bytes(JsonObject list, byte[] before) =>
        JsonNode.DeepEquals(list, JsonNode.Parse(before)) ? before : Encoding.UTF8.GetBytes(list.ToJsonString(Readable) + "\n");
}
