using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ayrport.Format;

/// <summary>
/// An <c>.ayr</c> file that was opened: a reader of the Ayrport format, version 1.0. The specification and its rules
/// (ZIP-6, LIST-3 and so on) are in the repository of the format, which NOTICE names.
/// <para>
/// Everything in a file is what a stranger wrote. The texts are plain text and no HTML, and nothing in it proves who
/// made it (SEC-12, SEC-13, ID-3).
/// </para>
/// </summary>
public sealed class AyrFile
{
    public const string MediaType = "application/vnd.ayrport.ayr+zip";
    public const string Extension = ".ayr";

    /// <summary>The version of the format that is written here. Every version that begins with the same number is read (VER-3).</summary>
    public const string Format = "1.0";

    private const string ContentsName = "ayr.json", SourceFolder = "source/", SourceName = "source/source.json";

    private readonly Stream _file;
    private readonly Dictionary<string, AyrEntry> _entries;
    private readonly HashSet<string> _compared = [];

    private AyrFile(Stream file, JsonElement contents, string fingerprint, IReadOnlyList<AyrEntry> all)
    {
        _file = file;
        All = all;
        Contents = contents;
        Fingerprint = fingerprint;
        _entries = all.Skip(2).ToDictionary(entry => entry.Name);
    }

    /// <summary>
    /// The contents list, <c>ayr.json</c>. Its form was checked, so a member that the specification requires is there.
    /// It can have members that nobody here knows (VER-4).
    /// </summary>
    public JsonElement Contents { get; }

    /// <summary>The SHA-256 of <c>ayr.json</c>. Two files with the same one play the same (ID-5).</summary>
    public string Fingerprint { get; }

    /// <summary>Every entry, in the order of the file.</summary>
    internal IReadOnlyList<AyrEntry> All { get; }

    /// <summary>
    /// Every entry but <c>mimetype</c> and <c>ayr.json</c>. Those that begin with <c>source/</c> or <c>META-INF/</c> are
    /// never handed to a work (SRC-4).
    /// </summary>
    public IReadOnlyCollection<AyrEntry> Entries => _entries.Values;

    public AyrEntry? Find(string name) => _entries.GetValueOrDefault(name);

    /// <summary>
    /// Opens a file after the checks of ZIP-19. They need the records of the ZIP and its lists only, so a large file is
    /// opened as quickly as a small one, and its contents aren't compared yet: see <see cref="CompareAllAsync"/>.
    /// </summary>
    /// <param name="file">
    /// The whole file, with a position that can be set. It stays the caller's, has to stay open for as long as entries
    /// are read, and nobody else may change it.
    /// </param>
    /// <exception cref="AyrException">The file isn't opened.</exception>
    public static Task<AyrFile> OpenAsync(Stream file, AyrLimits? limits = null, CancellationToken ct = default) =>
        OpenAsync(file, limits, unpack: true, ct);

    /// <summary>
    /// Opens a file and unpacks nothing at all, for a program that leaves unpacking to an isolated one: the contents list is
    /// never compressed. All checks of ZIP-19 but those of the list of a source part, which can be compressed.
    /// </summary>
    /// <inheritdoc cref="OpenAsync(Stream, AyrLimits?, CancellationToken)"/>
    public static Task<AyrFile> OpenPackedAsync(Stream file, AyrLimits? limits = null, CancellationToken ct = default) =>
        OpenAsync(file, limits, unpack: false, ct);

    private static async Task<AyrFile> OpenAsync(Stream file, AyrLimits? limits, bool unpack, CancellationToken ct)
    {
        limits ??= new();
        if (file.Length > limits.File)
            throw AyrLimits.TooLarge("The file is too large.");

        var container = await Container.ReadAsync(file, ct);
        var all = container.Entries;
        var mediaType = new byte[MediaType.Length];
        if (all is not [{ Name: "mimetype", Stored: true } type, ..] || type.PackedSize != mediaType.Length)
            throw AyrException.Refuse("ZIP-1", "The file doesn't begin with the media type of the format.");
        await type.Open(file).ReadExactlyAsync(mediaType, ct);
        if (Encoding.Latin1.GetString(mediaType) != MediaType)
            throw AyrException.Refuse("ZIP-1", "The file has another media type.");
        if (all is not [_, { Name: ContentsName, Stored: true } list, ..])
            throw AyrException.Refuse("ZIP-2", "The contents list isn't the second entry.");

        var json = await ReadAsync(file, list, "LIST-1", ct);
        var contents = StrictJson.Parse(json, "LIST-1", ContentsName);
        ContentsRules.CheckVersion(contents);
        if (container.Fault is { } fault)
            throw fault;
        if (type.Crc != Crc32.Of(mediaType))
            throw AyrException.Refuse("ZIP-10", "The media type has a wrong CRC-32.", type.Name);
        limits.Check(all);
        Names.Check(all);

        var others = all.Skip(2).ToArray();
        var source = others.Where(entry => entry.Name.StartsWith(SourceFolder, StringComparison.Ordinal)).ToArray();
        ContentsRules.Check(contents, others.Except(source)
            .Where(entry => !entry.Name.StartsWith("META-INF/", StringComparison.Ordinal)).ToDictionary(entry => entry.Name));
        if (source.Length > 0 && unpack)
            await CheckSourceAsync(file, contents, source, ct);
        return new(file, contents, Convert.ToHexStringLower(SHA256.HashData(json)), all);
    }

    /// <summary>
    /// Compares every entry with its size and SHA-256 (ZIP-20), also those of the source part. A program that takes files
    /// for others does this before anybody gets one. What is in <c>META-INF/</c> isn't used here and not looked at.
    /// </summary>
    /// <exception cref="AyrException">An entry is damaged.</exception>
    public async Task CompareAllAsync(CancellationToken ct = default)
    {
        foreach (var entry in _entries.Values)
            if (entry.Sha256 is not null)
                await CompareAsync(entry, ct);
    }

    /// <summary>
    /// The content of an entry, compared as a whole before the first byte is handed out (ZIP-20). That happens once for
    /// each entry. Only one read at a time may run on a file.
    /// </summary>
    /// <exception cref="AyrException">The entry is damaged.</exception>
    public async Task<Stream> OpenAsync(AyrEntry entry, CancellationToken ct = default)
    {
        await CompareAsync(entry, ct);
        return entry.Open(_file);
    }

    /// <summary>The bytes of <c>ayr.json</c>, which <see cref="Fingerprint"/> is of.</summary>
    public Task<Stream> OpenContentsAsync() => Task.FromResult(All[1].Open(_file));

    /// <summary>Copies the content of an entry and compares it on the way (ZIP-20), which is one pass instead of two.</summary>
    /// <exception cref="AyrException">The entry is damaged. Nothing that was copied may be used.</exception>
    public async Task CopyAsync(AyrEntry entry, Stream to, CancellationToken ct = default)
    {
        if (await entry.CopyAsync(_file, to, ct) != entry.Sha256) throw entry.Damaged();
        _compared.Add(entry.Name);
    }

    /// <summary>Whether an entry can have this name: ZIP-11 to ZIP-13, and at most 240 bytes.</summary>
    public static bool Allows(string name)
    {
        if (Encoding.UTF8.GetByteCount(name) > Container.MaxNameBytes) return false;
        try { Names.CheckOne(name); }
        catch (AyrException) { return false; }
        return true;
    }

    private async Task CompareAsync(AyrEntry entry, CancellationToken ct)
    {
        if (_compared.Contains(entry.Name))
            return;
        if (await entry.CopyAsync(_file, Stream.Null, ct) != (entry.Sha256 ?? throw new ArgumentException(
            "This entry is in no list, so nothing says what its content should be.", nameof(entry))))
            throw entry.Damaged();
        _compared.Add(entry.Name);
    }

    /// <summary>SRC-1 and SRC-2. A file without the source part that its contents list names is right too (SRC-3).</summary>
    private static async Task CheckSourceAsync(Stream file, JsonElement contents, AyrEntry[] source, CancellationToken ct)
    {
        if (source.FirstOrDefault(entry => entry.Name == SourceName) is not { } list)
            throw AyrException.Refuse("SRC-1", "The source part has no list.");
        var json = await ReadAsync(file, list, "SRC-1", ct);
        list.Sha256 = Convert.ToHexStringLower(SHA256.HashData(json));
        if (!contents.TryGetProperty("source", out var named) ||
            ContentsRules.Text(named, "sha256") != list.Sha256)
            throw AyrException.Refuse("SRC-1", "The list of the source part isn't the one that the contents list names.");
        ContentsRules.CheckSource(StrictJson.Parse(json, "SRC-1", SourceName),
            source.Where(entry => entry != list).ToDictionary(entry => entry.Name[SourceFolder.Length..]));
    }

    /// <summary>A small entry that the checks themselves need. When it is damaged, the file is refused.</summary>
    private static async Task<byte[]> ReadAsync(Stream file, AyrEntry entry, string rule, CancellationToken ct)
    {
        if (entry.Size > StrictJson.MaxBytes)
            throw AyrException.Refuse(rule, "The list is larger than 1 MiB.", entry.Name);
        using var content = new MemoryStream();
        try { await entry.CopyAsync(file, content, ct); }
        catch (AyrException error) when (error.Answer == AyrAnswer.Damaged)
        { throw AyrException.Refuse("ZIP-10", error.Message, entry.Name); }
        return content.ToArray();
    }
}
