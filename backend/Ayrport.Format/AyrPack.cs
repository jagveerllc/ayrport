using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ayrport.Format;

/// <summary>A file of a work that isn't packed yet, with its name inside the work.</summary>
public sealed record AyrPart(string Name, Func<CancellationToken, Task<Stream>> OpenAsync)
{
    /// <summary>Its size and lowercase SHA-256, when they are known: then it is read once, not twice.</summary>
    public (long Size, string Sha256)? Known { get; init; }

    public static AyrPart Of(string name, byte[] content) => new(name, _ => Task.FromResult<Stream>(new MemoryStream(content)));
}

/// <summary>What a work that isn't packed yet says of itself, complete and checked.</summary>
/// <param name="Contents">Its <c>ayr.json</c>, with the size, the SHA-256 and the type of every file.</param>
/// <param name="Fingerprint">That of the packed file, if nothing changes until then.</param>
public sealed record AyrDraft(JsonElement Contents, string Fingerprint);

/// <summary>Makes an <c>.ayr</c> file from the files of a work.</summary>
public static class AyrPack
{
    private const string ContentsName = "ayr.json", SourceFolder = "source/", SourceName = "source/source.json";

    private static readonly JsonSerializerOptions Readable = new()
        { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The files that an <c>ayr.json</c> names outside its list of files (LIST-4): the cover, transcripts, the texts of licenses
    /// and what a preview may load. None of a list that is written wrongly.
    /// </summary>
    public static IReadOnlySet<string> FilesNamed(string contents)
    {
        try
        {
            using var list = JsonDocument.Parse(contents);
            return ContentsRules.FilesNamed(list.RootElement).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return new HashSet<string>(); }
    }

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
        var (list, contents, source, works, sources) = await CompleteAsync(files, ct);
        Check(contents, works, sources);
        var writer = new AyrWriter(to);
        await writer.AddAsync("mimetype", new MemoryStream(Encoding.ASCII.GetBytes(AyrFile.MediaType)), stored: true, ct);
        await writer.AddAsync(ContentsName, new MemoryStream(contents), stored: true, ct);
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
    /// Everything that <see cref="WriteAsync"/> says about the files, without packing them. What is in them isn't looked at.
    /// </summary>
    /// <exception cref="AyrException">The files don't make a right one.</exception>
    public static async Task<AyrDraft> CheckAsync(IReadOnlyCollection<AyrPart> files, CancellationToken ct = default)
    {
        var (_, contents, _, works, sources) = await CompleteAsync(files, ct);
        return new(Check(contents, works, sources), Convert.ToHexStringLower(SHA256.HashData(contents)));
    }

    private static JsonElement Check(byte[] contents, AyrPart[] works, AyrPart[] sources)
    {
        var list = StrictJson.Parse(contents, "LIST-1", ContentsName);
        ContentsRules.CheckVersion(list);
        // Whether a file is stored is decided by its type, so nothing here can be wrong about that.
        AyrEntry Entry(string name, long size) => new() { Name = name, Size = size, PackedSize = size, Stored = true, Offset = 0 };
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var file in list.GetProperty("files").EnumerateArray())
            sizes[file.GetProperty("path").GetString()!] = file.GetProperty("size").GetInt64();
        var entries = works.Select(file => Entry(file.Name, sizes[file.Name])).ToArray();
        Names.Check([Entry("mimetype", 0), Entry(ContentsName, contents.Length), .. entries, .. sources.Select(file => Entry(file.Name, 0))]);
        ContentsRules.Check(list, entries.ToDictionary(entry => entry.Name));
        return list;
    }

    private static async Task<(JsonObject List, byte[] Contents, byte[]? Source, AyrPart[] Works, AyrPart[] Sources)> CompleteAsync(
        IReadOnlyCollection<AyrPart> files, CancellationToken ct)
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
        return (list, Bytes(list, before), source, works, sources);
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
            var (size, sha256) = file.Known ?? await MeasureAsync(file, ct);
            entry["size"] = size;
            entry["sha256"] = sha256;
            entries.Add((JsonNode)entry);
        }
        return entries;
    }

    private static async Task<(long Size, string Sha256)> MeasureAsync(AyrPart file, CancellationToken ct)
    {
        await using var content = await file.OpenAsync(ct);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        long size = 0;
        for (int read; (read = await content.ReadAsync(buffer, ct)) > 0; size += read) sha256.AppendData(buffer, 0, read);
        return (size, Convert.ToHexStringLower(sha256.GetHashAndReset()));
    }

    private static string TypeOf(JsonObject list, string name) =>
        list["files"]!.AsArray().First(file => (string?)file!["path"] == name)!["type"] is JsonValue type &&
        type.TryGetValue<string>(out var text) ? text : "";

    /// <summary>The list as bytes. One that was complete before stays as it is, so that its fingerprint does too.</summary>
    private static byte[] Bytes(JsonObject list, byte[] before) =>
        JsonNode.DeepEquals(list, JsonNode.Parse(before)) ? before : Encoding.UTF8.GetBytes(list.ToJsonString(Readable) + "\n");
}
