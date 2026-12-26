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
                Write(archive, "ayrport-game.json", "{\"schemaVersion\":2,\"runtime\":\"web\",\"entrypoint\":\"index.html\"}");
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
    public async Task Extracts_a_package_from_inside_its_single_folder_without_a_manifest()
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
                Write(archive, "Export/index.html", "<canvas></canvas>");
                Write(archive, "Export/js/game.js", "run()");
                Write(archive, "__MACOSX/Export/._index.html", "resource fork");
            }

            var result = await GamePackageProcessor.ProcessOrRejectAsync(archivePath, output);
            Assert.Null(result.RejectionCode);
            Assert.Equal(["index.html", "js/game.js"], result.Package!.Files.Select(f => f.Path));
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

    private const string Loads = """<!doctype html><script src="ayrport.v2.js"></script><script src="game.js"></script>""";

    [Theory]
    [InlineData(Loads, "ayrport.v2.js")]
    [InlineData("<SCRIPT defer SRC = './lib/ayrport.v2.js?v=2'></SCRIPT>", "lib/ayrport.v2.js")]
    [InlineData("<script\n  type=text/javascript src=/sdk/ayrport.v2.js></script>", "sdk/ayrport.v2.js")]
    [InlineData("<script src='js/../my%20files/ayrport.v2.js'></script>", "my files/ayrport.v2.js")]
    public async Task A_page_that_loads_the_game_SDK_gets_it_where_it_looks(string page, string path)
    {
        var files = await ReleaseAsync(("index.html", page), ("game.js", "run()"));

        Assert.Equal(["game.js", "index.html", path], files.Keys.Order(StringComparer.Ordinal).OrderBy(name => name == path));
        Assert.Equal(await File.ReadAllTextAsync(Path.Combine(Repository.Root, "sdk", "javascript", "ayrport.v2.js")), files[path]);
        Assert.Equal(page, files["index.html"]);
    }

    [Fact]
    public async Task A_copy_of_the_game_SDK_in_the_package_stays()
    {
        Assert.Equal("mine", (await ReleaseAsync(("Export/index.html", Loads), ("Export/ayrport.v2.js", "mine")))["ayrport.v2.js"]);
        Assert.Equal(2, (await ReleaseAsync(("index.html", Loads), ("Ayrport.v2.js", "mine"))).Count);
    }

    [Theory]
    [InlineData("<canvas></canvas><p>ayrport.v2.js</p>")]
    [InlineData("<script data-src='ayrport.v2.js' src='game.js'></script>")]
    [InlineData("<script src='not-ayrport.v2.js'></script><script src='ayrport.v2.js/more.js'></script>")]
    [InlineData("<script src='https://example.com/ayrport.v2.js'></script><script src='//example.com/ayrport.v2.js'></script>")]
    [InlineData("<script src='data:text/javascript,ayrport.v2.js'></script><script src=''></script><script src='https://'></script>")]
    // Paths a release can't have: outside it, never served, and inside a file.
    [InlineData("<script src='%2e%2e%2f%2e%2e%2fayrport.v2.js'></script>")]
    [InlineData("<script src='lib%5Cayrport.v2.js'></script><script src='lib//ayrport.v2.js'></script>")]
    [InlineData("<script src='api/ayrport.v2.js'></script>")]
    [InlineData("<script src='game.js/ayrport.v2.js'></script>")]
    public async Task Any_other_page_leaves_the_package_as_it_is(string page) =>
        Assert.Equal(["game.js", "index.html"], (await ReleaseAsync(("index.html", page), ("game.js", "run()"))).Keys.Order());

    [Fact]
    public async Task A_package_without_room_for_the_game_SDK_is_accepted_without_it()
    {
        var full = Enumerable.Range(1, GamePackageInspector.MaxFiles - 1).Select(i => ($"levels/{i}.txt", "")).Prepend(("index.html", Loads));
        Assert.DoesNotContain("ayrport.v2.js", (await ReleaseAsync([.. full])).Keys);
    }

    /// <summary>The files of the release that a package becomes, after the checks of the trusted side.</summary>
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
