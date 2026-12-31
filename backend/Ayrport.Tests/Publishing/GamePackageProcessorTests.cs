using System.IO.Compression;
using System.Security.Cryptography;
using Ayrport.Application.Publishing;
using Ayrport.Processor;

namespace Ayrport.Tests.Publishing;

public sealed class GamePackageProcessorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Produces_an_inventory_of_exact_extracted_bytes(bool pageAlone)
    {
        var root = Path.Combine(Path.GetTempPath(), "ayrport-processor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var archivePath = Path.Combine(root, "upload.zip");
            var output = Path.Combine(root, "release");
            await using (var archiveStream = File.Create(archivePath))
            using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                Write(archive, "ayrport-game.json", GamePackageInspectorTests.WebManifest);
                Write(archive, "index.html", "<html><button>Play</button></html>");
                if (!pageAlone)
                {
                    Write(archive, "index.js", "const game = true;");
                    Write(archive, "index.wasm", "wasm bytes");
                    Write(archive, "index.pck", "pack bytes");
                }
            }

            var package = await GamePackageProcessor.ProcessAsync(archivePath, output);
            Assert.Equal(pageAlone ? 2 : 5, package.Files.Count);
            await Ayrport.Application.Publishing.ProcessedOutputVerifier.VerifyAsync(output, package.ArchiveSha256);
            Assert.Equal("index.html", package.EntryPoint);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(archivePath))),
                package.ArchiveSha256);
            Assert.Equal("<html><button>Play</button></html>",
                await File.ReadAllTextAsync(Path.Combine(output, "index.html")));
            Assert.True(File.Exists(Path.Combine(output, "release-inventory.json")));
            Assert.Equal(package.Files.Sum(f => f.Bytes), package.TotalBytes);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Extracts_a_package_from_inside_its_single_folder_with_a_manifest()
    {
        var root = Path.Combine(Path.GetTempPath(), "ayrport-processor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var archivePath = Path.Combine(root, "upload.zip");
            var output = Path.Combine(root, "release");
            await using (var archiveStream = File.Create(archivePath))
            using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                archive.CreateEntry("Export/");
                Write(archive, "Export/ayrport-game.json", GamePackageInspectorTests.WebManifest);
                Write(archive, "Export/index.html", "<canvas></canvas>");
                Write(archive, "Export/js/game.js", "run()");
                Write(archive, "Export/art/été 月 (1)@2x.svg", "<svg/>");
                Write(archive, "Export/art/.DS_Store", "Finder");
                Write(archive, "__MACOSX/Export/._index.html", "resource fork");
            }

            var result = await GamePackageProcessor.ProcessOrRejectAsync(archivePath, output);
            Assert.Null(result.RejectionCode);
            Assert.Equal(["ayrport-game.json", "index.html", "js/game.js", "art/été 月 (1)@2x.svg"], result.Package!.Files.Select(f => f.Path));
            await Ayrport.Application.Publishing.ProcessedOutputVerifier.VerifyAsync(output,
                result.Package.ArchiveSha256);
            Assert.Equal("run()", await File.ReadAllTextAsync(Path.Combine(output, "js", "game.js")));
            Assert.False(Directory.Exists(Path.Combine(output, "Export")));
            Assert.False(Directory.Exists(Path.Combine(output, "__MACOSX")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task A_refused_package_leaves_only_its_rejection()
    {
        var root = Path.Combine(Path.GetTempPath(), "ayrport-processor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var archivePath = Path.Combine(root, "upload.zip");
            var output = Path.Combine(root, "release");
            await using (var archiveStream = File.Create(archivePath))
            using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                Write(archive, "build/index.html", "<canvas></canvas>");
                Write(archive, "notes.txt", "read me");
            }

            var result = await GamePackageProcessor.ProcessOrRejectAsync(archivePath, output);
            Assert.Null(result.Package);
            Assert.Equal(PackageRejections.IndexInSubfolder, result.RejectionCode);
            Assert.Equal([PackageRejection.FileName], Directory.GetFileSystemEntries(output).Select(Path.GetFileName));
            var refused = await Assert.ThrowsAsync<PackageRejectedException>(() =>
                ProcessedOutputVerifier.VerifyAsync(output, new string('a', 64)));
            Assert.Equal(PackageRejections.IndexInSubfolder, refused.Code);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("art/50%.png", PackageRejections.UnsafePath, "“art/50%.png” has a name that can't be used.")]
    [InlineData("js/index.js.map", PackageRejections.PrivateFile, "“js/index.js.map” has the name of a key,")]
    [InlineData("api/scores.json", PackageRejections.ReservedName, "“api/scores.json” is at a path that Ayrport keeps")]
    [InlineData("INDEX.html", PackageRejections.DuplicatePath, "“INDEX.html” is there twice,")]
    public async Task A_refused_file_is_named_to_the_publisher(string file, string code, string detail)
    {
        var root = Path.Combine(Path.GetTempPath(), "ayrport-processor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var archivePath = Path.Combine(root, "upload.zip");
            var output = Path.Combine(root, "release");
            await using (var archiveStream = File.Create(archivePath))
            using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                Write(archive, "ayrport-game.json", GamePackageInspectorTests.WebManifest);
                Write(archive, "index.html", "<canvas></canvas>");
                Write(archive, file, "x");
            }

            await GamePackageProcessor.ProcessOrRejectAsync(archivePath, output);

            var refused = await Assert.ThrowsAsync<PackageRejectedException>(() =>
                ProcessedOutputVerifier.VerifyAsync(output, new string('a', 64)));
            Assert.Equal((code, file), (refused.Code, refused.File));
            Assert.StartsWith(detail, PackageRejections.Explain(refused.Code, refused.File));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task A_damaged_entry_is_an_unreadable_zip_and_leaves_nothing_else()
    {
        var root = Path.Combine(Path.GetTempPath(), "ayrport-processor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var archivePath = Path.Combine(root, "upload.zip");
            var output = Path.Combine(root, "release");
            await using (var archiveStream = File.Create(archivePath))
            using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                Write(archive, "index.html", "<canvas></canvas>");
                Write(archive, "data.txt", string.Concat(Enumerable.Repeat("level data ", 500)));
                Write(archive, "ayrport-game.json", GamePackageInspectorTests.WebManifest);
            }
            // Make data.txt's deflate stream start with an invalid block type, keeping the ZIP's directory intact.
            var bytes = await File.ReadAllBytesAsync(archivePath);
            var header = bytes.AsSpan(4).IndexOf("PK\u0003\u0004"u8) + 4;
            var start = header + 30 + BitConverter.ToUInt16(bytes, header + 26) + BitConverter.ToUInt16(bytes, header + 28);
            bytes[start] = 0xFF;
            await File.WriteAllBytesAsync(archivePath, bytes);

            var result = await GamePackageProcessor.ProcessOrRejectAsync(archivePath, output);
            Assert.Equal(PackageRejections.NotZip, result.RejectionCode);
            Assert.Equal([PackageRejection.FileName], Directory.GetFileSystemEntries(output).Select(Path.GetFileName));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task The_processor_does_not_inject_a_missing_sdk()
    {
        const string page = """<script src="ayrport.v2.js"></script>""";
        var built = await ReleaseAsync(("index.html", page), ("ayrport-game.json", GamePackageInspectorTests.WebManifest));
        Assert.Equal(page, built["index.html"]);
        Assert.DoesNotContain("ayrport.v2.js", built.Keys);
    }

    private static async Task<Dictionary<string, string>> ReleaseAsync(params (string Path, string Text)[] files)
    {
        var root = Directory.CreateTempSubdirectory("ayrport-processor-").FullName;
        try
        {
            var (archivePath, output) = (Path.Combine(root, "upload.zip"), Path.Combine(root, "release"));
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
                foreach (var (path, text) in files) Write(archive, path, text);
            var archiveHash = (await GamePackageProcessor.ProcessAsync(archivePath, output)).ArchiveSha256;
            var release = await ProcessedOutputVerifier.VerifyAsync(output, archiveHash);
            return release.Files.ToDictionary(file => file.Path, file => File.ReadAllText(Path.Combine(output, file.Path)));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void Write(ZipArchive archive, string path, string text)
    {
        using var stream = new StreamWriter(archive.CreateEntry(path).Open());
        stream.Write(text);
    }
}
