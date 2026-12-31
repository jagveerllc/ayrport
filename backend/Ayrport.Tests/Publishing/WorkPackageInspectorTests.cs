using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Publishing;

public sealed class WorkPackageInspectorTests
{
    [Fact]
    public void Processor_and_desktop_preflight_share_web_package_cases()
    {
        using var cases = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,
            "package-validation.json")));
        foreach (var item in cases.RootElement.EnumerateArray())
        {
            var manifest = item.TryGetProperty("manifest", out var text) ? text.GetString()! :
                WebManifest;
            var files = new List<(string, string)> { ("index.html", "game"), ("ayrport-game.json", manifest) };
            files.AddRange(item.GetProperty("extraFiles").EnumerateArray().Select(file => (file.GetString()!, "x")));
            using var zip = Package(files.ToArray());
            if (item.GetProperty("valid").GetBoolean())
                Assert.Equal("index.html", WorkPackageInspector.Inspect(zip).EntryPoint);
            else
                Assert.Throws<PackageRejectedException>(() => WorkPackageInspector.Inspect(zip));
        }
    }

    [Fact]
    public void Rejects_a_misnamed_manifest_before_extraction()
    {
        using var zip = Package(("Book/Ayrport-Game.json", WebManifest), ("Book/index.html", "story"));
        Assert.Equal(PackageRejections.InvalidManifest, Refusal(zip));
    }

    [Fact]
    public void Accepts_a_minimal_web_export_without_executing_it()
    {
        using var zip = Package(("ayrport-game.json", WebManifest),
            ("index.html", "<html></html>"), ("game.js", "start"), ("game.wasm", "wasm"), ("game.pck", "pack"));
        var result = WorkPackageInspector.Inspect(zip);
        Assert.Equal("index.html", result.EntryPoint);
        Assert.Equal(5, result.Files.Count);
    }

    [Theory]
    [InlineData("../escape.js")]
    [InlineData("/absolute.js")]
    [InlineData("game/../../escape.js")]
    [InlineData("C:/escape.js")]
    [InlineData("game\\escape.js")]
    public void Refuses_paths_that_could_escape_the_release_prefix(string badPath)
    {
        using var zip = Package((badPath, "bad"));
        Assert.Equal(PackageRejections.UnsafePath, Refusal(zip));
    }

    [Fact]
    public void Refuses_case_collisions_that_could_overwrite_a_file()
    {
        using var zip = Package(("Game.js", "first"), ("game.js", "second"));
        Assert.Equal(PackageRejections.DuplicatePath, Refusal(zip));
    }

    [Fact]
    public void Refuses_symlinks_even_when_their_names_are_safe()
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            var link = archive.CreateEntry("link.js");
            link.ExternalAttributes = unchecked((int)0xA0000000);
        }
        zip.Position = 0;
        Assert.Equal(PackageRejections.Link, Refusal(zip));
    }

    [Fact]
    public void Refuses_a_flood_of_directory_entries()
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            for (var i = 0; i <= WorkPackageInspector.MaxEntries; i++)
                archive.CreateEntry($"directory-{i}/");
        zip.Position = 0;
        Assert.Equal(PackageRejections.TooManyFiles, Refusal(zip));
    }

    [Fact]
    public void Accepts_v3_modules_and_nested_assets_without_godot_files()
    {
        using var zip = Package(("ayrport-game.json", WebManifest),
            ("index.html", "<script type='module' src='./assets/game.mjs'></script>"),
            ("assets/game.mjs", "export const score = 0;"), ("assets/style.css", "body { margin: 0; }"));
        Assert.Equal(4, WorkPackageInspector.Inspect(zip).Files.Count);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("not JSON")]
    [InlineData("{\"schemaVersion\":1,\"engine\":\"godot\",\"entrypoint\":\"index.html\"}")]
    [InlineData("{\"schemaVersion\":2,\"runtime\":\"web\",\"entrypoint\":\"index.html\"}")]
    [InlineData("{\"schemaVersion\":2,\"entrypoint\":\"index.html\"}")]
    [InlineData("{\"schemaVersion\":2,\"runtime\":\"native\",\"entrypoint\":\"index.html\"}")]
    [InlineData("{\"schemaVersion\":2,\"runtime\":\"web\",\"entrypoint\":\"../index.html\"}")]
    [InlineData("{\"schemaVersion\":2,\"runtime\":\"web\",\"entrypoint\":\"https://example.com\"}")]
    [InlineData("{\"schemaVersion\":2,\"runtime\":\"web\",\"entrypoint\":\"index.html\",\"engine\":false}")]
    [InlineData("{\"schemaVersion\":2,\"schemaVersion\":1,\"runtime\":\"web\",\"entrypoint\":\"index.html\"}")]
    public void Rejects_invalid_or_unsupported_manifests(string manifest)
    {
        using var zip = Package(("ayrport-game.json", manifest), ("index.html", "game"));
        Assert.Equal(PackageRejections.InvalidManifest, Refusal(zip));
    }

    [Theory]
    [InlineData("Index.html", PackageRejections.MissingIndex)]
    [InlineData("build/index.html", PackageRejections.IndexInSubfolder)]
    public void Requires_exact_root_entrypoint(string entrypoint, string code)
    {
        using var zip = Package(("ayrport-game.json", WebManifest), (entrypoint, "game"));
        Assert.Equal(code, Refusal(zip));
    }

    [Fact]
    public void Rejects_a_package_without_a_manifest()
    {
        using var zip = Package(("index.html", "<canvas></canvas>"), ("game.js", "run()"));
        Assert.Equal(PackageRejections.InvalidManifest, Refusal(zip));
    }

    [Theory]
    [InlineData("MyWork/")]
    [InlineData("MyWork/web/")]
    public void A_package_inside_one_folder_is_read_from_inside_it(string folder)
    {
        using var zip = Package((folder, ""), (folder + "index.html", "<canvas></canvas>"),
            (folder + "assets/game.js", "run()"), (folder + "ayrport-game.json", WebManifest),
            ("__MACOSX/" + folder + "._index.html", "resource fork"));
        var result = WorkPackageInspector.Inspect(zip);
        Assert.Equal(folder, result.Root);
        Assert.Equal(["index.html", "assets/game.js", "ayrport-game.json"], result.Files.Select(file => file.Path));
        Assert.Equal(result.Files.Sum(file => file.Bytes), result.TotalBytes);
    }

    [Fact]
    public void A_folder_beside_other_entries_stays_a_folder()
    {
        using var zip = Package(("build/index.html", "game"), ("README.txt", "read me"));
        Assert.Equal(PackageRejections.IndexInSubfolder, Refusal(zip));
        using var nested = Package(("build/index.html", "game"), ("other/index.html", "game"));
        Assert.Equal(PackageRejections.IndexInSubfolder, Refusal(nested));
    }

    [Theory]
    [InlineData("README.txt")]
    [InlineData("assets/game.js")]
    public void A_package_without_index_html_says_so(string only)
    {
        using var zip = Package((only, "data"));
        Assert.Equal(PackageRejections.MissingIndex, Refusal(zip));
    }

    [Fact]
    public void Refuses_a_file_where_another_path_needs_a_folder()
    {
        using var zip = Package(("index.html", "game"), ("assets", "a file"), ("Assets/game.js", "run()"));
        Assert.Equal(PackageRejections.DuplicatePath, Refusal(zip));
    }

    [Theory]
    [InlineData("release-inventory.json")]
    [InlineData("package-rejection.json")]
    [InlineData("Release-Inventory.json")]
    [InlineData("__launch")]
    [InlineData("__session")]
    [InlineData("__preview")]
    [InlineData("__PREVIEW/play")]
    [InlineData("api")]
    [InlineData("api/scores.json")]
    [InlineData("MCP/index.html")]
    [InlineData("health/live")]
    [InlineData(".well-known/oauth-protected-resource/mcp")]
    public void Refuses_paths_the_processor_writes_or_work_hosts_answer_themselves(string reserved)
    {
        using var zip = Package(("index.html", "game"), (reserved, "{}"));
        Assert.Equal(PackageRejections.ReservedName, Refusal(zip));
        using var nested = Package(("index.html", "game"), ("ayrport-game.json", WebManifest), ("data/" + reserved, "{}"));
        if (reserved.StartsWith('.'))
        {
            Assert.Equal(PackageRejections.UnsafePath, Refusal(nested));
            return;
        }
        Assert.Single(WorkPackageInspector.Inspect(nested).Files, file => file.Path == "data/" + reserved);
    }

    [Fact]
    public void Refuses_what_is_not_a_zip()
    {
        using var notZip = new MemoryStream("Rar!\u001a\u0007\u0000 not a zip"u8.ToArray());
        Assert.Equal(PackageRejections.NotZip, Refusal(notZip));
    }

    [Fact]
    public void Refuses_paths_longer_than_the_release_store_takes()
    {
        using var zip = Package(("index.html", "game"), (string.Join('/', Enumerable.Repeat(new string('a', 200), 3)), "x"));
        Assert.Equal(PackageRejections.UnsafePath, Refusal(zip));
    }

    /// <summary>A silent sound or a blank texture shrinks to almost nothing. Only the size of the whole work counts.</summary>
    [Fact]
    public void Accepts_a_file_that_compresses_to_almost_nothing()
    {
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("index.html").Open()))
                writer.Write("game");
            using (var writer = new StreamWriter(archive.CreateEntry("ayrport-game.json").Open()))
                writer.Write(WebManifest);
            using var zeros = archive.CreateEntry("zeros.bin", CompressionLevel.SmallestSize).Open();
            zeros.Write(new byte[4 * 1024 * 1024]);
        }
        zip.Position = 0;
        Assert.Equal(4 * 1024 * 1024 + 4 + WebManifest.Length, WorkPackageInspector.Inspect(zip).TotalBytes);
    }

    [Fact]
    public void Refuses_more_files_than_a_release_holds()
    {
        var entries = Enumerable.Range(0, WorkPackageInspector.MaxFiles).Select(i => ($"f{i}.txt", "x"))
            .Append(("index.html", "game")).ToArray();
        using var zip = Package(entries);
        Assert.Equal(PackageRejections.TooManyFiles, Refusal(zip));
    }

    private static string Refusal(Stream zip) =>
        Assert.Throws<PackageRejectedException>(() => WorkPackageInspector.Inspect(zip)).Code;

    internal const string WebManifest = """{"schemaVersion":3,"runtime":"web","entrypoint":"index.html","action":"play","categories":["game"]}""";

    private static MemoryStream Package(params (string Path, string Data)[] entries)
    {
        var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, data) in entries)
            {
                var entry = archive.CreateEntry(path, CompressionLevel.NoCompression);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8, leaveOpen: false);
                writer.Write(data);
            }
        output.Position = 0;
        return output;
    }
}
