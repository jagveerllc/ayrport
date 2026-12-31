using System.IO.Compression;

namespace Ayrport.Application.Publishing;

public sealed record PackageFile(string Path, long Bytes);

/// <summary>What the inspector read from a package.</summary>
/// <param name="Files">Every file, by its path inside <paramref name="Root"/>.</param>
/// <param name="Root">
/// The folder the package is read from: <c>""</c>, or the folder every entry is in (<c>"MyWork/"</c>, or deeper when
/// that folder holds only one folder too), which the release doesn't keep.
/// </param>
public sealed record PackageInspection(string EntryPoint, IReadOnlyList<PackageFile> Files, long TotalBytes,
    string Root = "")
{
    public PackageDeclarations Declarations { get; init; } = PackageDeclarations.Unverified;
}

/// <summary>
/// Inspects an untrusted browser work package without extracting or executing it. Only the isolated processor runs
/// it; trusted code checks the processor's output again (<see cref="ProcessedOutputVerifier"/>). A refusal is a
/// <see cref="PackageRejectedException"/> with one of the fixed <see cref="PackageRejections"/> codes.
/// </summary>
public static class WorkPackageInspector
{
    public const long MaxArchiveBytes = 256L * 1024 * 1024;
    public const long MaxExpandedBytes = 512L * 1024 * 1024;
    public const int MaxFiles = 2_000;
    public const int MaxEntries = 4_000;
    public const int MaxManifestBytes = 32 * 1024;

    /// <summary>What macOS adds when it compresses a folder: never part of a work.</summary>
    public static bool IsMacMetadata(string name) => name.StartsWith("__MACOSX/", StringComparison.Ordinal) ||
        name.Split('/')[^1] == ".DS_Store";

    /// <summary>
    /// Root files a package can't have: the processor writes the first two beside a release's own, and work hosts
    /// answer <c>/__launch</c> and <c>/__session</c> themselves.
    /// </summary>
    public static readonly IReadOnlySet<string> ReservedRootFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "release-inventory.json", PackageRejection.FileName, "__launch", "__session" };

    /// <summary>Paths work hosts never serve (<c>WorkHostIsolation</c>): a file at or under one would be unreachable.</summary>
    public static readonly IReadOnlyList<string> ReservedFolders =
        ["api", "mcp", "health", "__preview", ".well-known/oauth-protected-resource"];

    /// <summary>The first path a work host would never serve from the package, or null.</summary>
    public static string? ReservedPath(IEnumerable<string> paths) => paths.FirstOrDefault(path =>
        ReservedRootFiles.Contains(path.Split('/', 2)[0]) || ReservedFolders.Any(folder =>
            path.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)));

    public static PackageInspection Inspect(Stream input)
    {
        if (!input.CanRead || !input.CanSeek)
            throw Rejected(PackageRejections.NotZip, "The package must be a seekable stream.");
        if (input.Length > MaxArchiveBytes)
            throw Rejected(PackageRejections.TooLarge, "The package is larger than 256 MiB.");

        ZipArchive archive;
        try { archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true); }
        catch (InvalidDataException error)
        { throw new PackageRejectedException(PackageRejections.NotZip, "The package is not a readable ZIP: " + error.Message); }
        using (archive)
        {
            var entries = ReadEntries(archive);
            var root = SharedRoot(entries);
            var files = new List<PackageFile>();
            long expanded = 0;
            ZipArchiveEntry? manifest = null;
            foreach (var entry in entries)
            {
                if (entry.FullName.EndsWith('/'))
                    continue;
                if (entry.Length < 0 || entry.Length > MaxExpandedBytes - expanded)
                    throw Rejected(PackageRejections.ExpandsTooLarge, "The expanded game is too large.");
                expanded += entry.Length;
                var path = entry.FullName[root.Length..];
                WorkPackageManifest.CheckEntrySize(path, entry.Length);
                files.Add(new PackageFile(path, entry.Length));
                if (files.Count > MaxFiles)
                    throw Rejected(PackageRejections.TooManyFiles, "The package has too many files.");
                if (path == WorkPackageManifest.FileName)
                    manifest = entry;
                else if (path.Equals(WorkPackageManifest.FileName, StringComparison.OrdinalIgnoreCase))
                    throw Rejected(PackageRejections.InvalidManifest, "Use the exact filename ayrport-game.json.");
            }

            var paths = files.Select(file => file.Path).ToArray();
            if (ReservedPath(paths) is { } reserved)
                throw Rejected(PackageRejections.ReservedName, "The package has a file at a reserved path.", reserved);
            PackageDeclarations declarations;
            if (manifest is null)
                declarations = WorkPackageManifest.Parse(null, paths);
            else if (manifest.Length > MaxManifestBytes)
                throw Rejected(PackageRejections.InvalidManifest, "The manifest is larger than 32 KiB.");
            else
            {
                using var manifestStream = OpenEntry(manifest);
                // Bound the actual decompressed bytes independently of ZIP metadata.
                var buffer = new byte[MaxManifestBytes + 1];
                var size = manifestStream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                if (size > MaxManifestBytes || size != manifest.Length)
                    throw Rejected(PackageRejections.InvalidManifest, "The manifest size is invalid.");
                using var bounded = new MemoryStream(buffer, 0, size, writable: false);
                declarations = WorkPackageManifest.Parse(bounded, paths);
            }
            return new PackageInspection(WorkPackageManifest.EntryPoint, files, expanded, root)
                { Declarations = declarations };
        }
    }

    /// <summary>
    /// Opens an entry's bytes. A damaged entry, or one in a compression method the runtime can't read, refuses the
    /// package as unreadable.
    /// </summary>
    public static Stream OpenEntry(ZipArchiveEntry entry)
    {
        try { return entry.Open(); }
        catch (InvalidDataException error)
        { throw new PackageRejectedException(PackageRejections.NotZip, "An entry can't be read: " + error.Message); }
    }

    /// <summary>
    /// Every entry but macOS's own, after the checks that need only the central directory: the entry count,
    /// each path, duplicates (in any case, or a file where another path needs a folder) and the entry's file type.
    /// </summary>
    private static List<ZipArchiveEntry> ReadEntries(ZipArchive archive)
    {
        IReadOnlyCollection<ZipArchiveEntry> all;
        try { all = archive.Entries; }
        catch (InvalidDataException error)
        { throw new PackageRejectedException(PackageRejections.NotZip, "The ZIP directory is damaged: " + error.Message); }
        if (all.Count > MaxEntries)
            throw Rejected(PackageRejections.TooManyFiles, "The package has too many entries.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<ZipArchiveEntry>(all.Count);
        foreach (var entry in all)
        {
            var name = entry.FullName;
            if (!PackagePath.IsSafe(name, directory: name.EndsWith('/')))
                throw Rejected(PackageRejections.UnsafePath, "The package contains an invalid path.", name);
            if (IsMacMetadata(name))
                continue;
            if (!names.Add(name))
                throw Rejected(PackageRejections.DuplicatePath, "The package contains duplicate or case-colliding paths.", name);

            // The upper 16 bits encode Unix file type when the archive was made on Unix.
            var type = (entry.ExternalAttributes >> 16) & 0xF000;
            if (type is not (0 or 0x8000 or 0x4000))
                throw Rejected(PackageRejections.Link, "Links and special files are not allowed in game packages.", name);

            var directory = name.EndsWith('/');
            if (!directory)
                files.Add(name);
            // Every folder this path is in, and the path itself when it is a folder entry.
            for (var slash = name.IndexOf('/'); slash >= 0; slash = name.IndexOf('/', slash + 1))
                folders.Add(name[..slash]);
            kept.Add(entry);
        }
        if (files.Overlaps(folders))
            throw Rejected(PackageRejections.DuplicatePath, "A file has the path of a folder.", files.First(folders.Contains));
        return kept;
    }

    /// <summary>
    /// The folder every entry is in, when there is one (repeated while that folder holds a single folder in turn):
    /// a ZIP of an exported folder rather than of its contents. <c>""</c> otherwise.
    /// </summary>
    private static string SharedRoot(IReadOnlyList<ZipArchiveEntry> entries)
    {
        var root = "";
        while (true)
        {
            string? folder = null;
            var hasFile = false;
            foreach (var entry in entries)
            {
                var rest = entry.FullName[root.Length..];
                if (rest.Length == 0)
                    continue; // The folder's own entry.
                var slash = rest.IndexOf('/');
                if (slash < 0)
                    return root; // A file at this level.
                var first = rest[..(slash + 1)];
                if (folder is null)
                    folder = first;
                else if (!string.Equals(folder, first, StringComparison.Ordinal))
                    return root; // Two folders at this level.
                hasFile |= rest.Length > first.Length;
            }
            // An empty folder is no package root: there is nothing to read from inside it.
            if (folder is null || !hasFile)
                return root;
            root += folder;
        }
    }

    private static PackageRejectedException Rejected(string code, string message, string? file = null) => new(code, message, file);
}
