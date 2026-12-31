using System.IO.Compression;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Processor;

namespace Ayrport.Tests.Publishing;

public sealed class ArtifactPackageTests
{
    private const string Manifest = """
        {"schemaVersion":3,"runtime":"web","entrypoint":"index.html",
         "previews":[{"slug":"ferry","title":"Ferry","durationSeconds":20,"mode":"clip"}]}
        """;
    private const string Preview = "previews/ferry/index.html";

    [Fact]
    public void Approval_digest_pins_the_version_mode_and_verified_preview_bytes()
    {
        var release = Guid.NewGuid();
        var preview = new ProcessedFile(Preview, 5, new string('a', 64));
        var clip = new ProcessedFile("previews/ferry/clip.webm", 12, new string('b', 64));
        var package = new ProcessedPackage("index.html", new string('f', 64), [preview, clip], 17);
        var declaration = new GameletDeclaration("ferry", "Ferry", "", 20, null, Mode: "clip");
        var digest = declaration.PreviewDigest(release, package);
        Assert.Equal(digest, declaration.PreviewDigest(release, package with { Files = [clip, preview] }));
        Assert.NotEqual(digest, declaration.PreviewDigest(Guid.NewGuid(), package));
        Assert.NotEqual(digest, (declaration with { Mode = "view" }).PreviewDigest(release, package));
        Assert.NotEqual(digest, declaration.PreviewDigest(release, package with
        {
            Files = [preview, clip with { Sha256 = new string('c', 64) }]
        }));
        Assert.Throws<PackageRejectedException>(() => declaration.PreviewDigest(release, package with
        {
            Files = [preview with { Bytes = 0 }, clip]
        }));

        // A shared file is part of what was approved: which one it is, and its bytes. The rest of the release isn't.
        var engine = new ProcessedFile("engine.js", 9, new string('d', 64));
        var game = package with { Files = [preview, clip, engine] };
        Assert.Equal(digest, declaration.PreviewDigest(release, game));
        var shares = declaration with { Shared = [engine.Path] };
        Assert.NotEqual(digest, shares.PreviewDigest(release, game));
        Assert.NotEqual(shares.PreviewDigest(release, game), shares.PreviewDigest(release, game with
        {
            Files = [preview, clip, engine with { Sha256 = new string('e', 64) }]
        }));
    }

    private static string Sharing(string path) =>
        Manifest.Replace("\"mode\":\"clip\"", $"\"mode\":\"clip\",\"shared\":[\"{path}\"]");

    [Fact]
    public void A_preview_shares_a_file_of_the_release_by_its_exact_path()
    {
        using var archive = Archive(Sharing("engine/index.wasm"), Preview, "engine/index.wasm");
        GamePackageInspector.Inspect(archive);
    }

    [Theory]
    [InlineData("missing.js")]
    [InlineData("Engine.js")]
    [InlineData("engine.*")]
    [InlineData("/engine.js")]
    [InlineData("index.html")]
    [InlineData("ayrport-game.json")]
    [InlineData("previews/ferry/own.js")]
    [InlineData("OWN.js")]
    public void A_shared_file_the_release_lacks_or_the_preview_has_itself_is_refused(string path)
    {
        using var archive = Archive(Sharing(path), Preview, "engine.js", "OWN.js", "previews/ferry/own.js");
        Assert.Equal(PackageRejections.InvalidManifest,
            Assert.Throws<PackageRejectedException>(() => GamePackageInspector.Inspect(archive)).Code);
    }

    [Fact]
    public void Utf8_marker_is_counted_and_accepted()
    {
        using var archive = Archive("\uFEFF" + Manifest, Preview);
        GamePackageInspector.Inspect(archive);
    }

    [Theory]
    [InlineData("index.html")]
    [InlineData(Preview)]
    public void Empty_entry_documents_are_rejected_at_intake(string empty)
    {
        using var archive = ArchiveWithEmptyFile(Manifest, empty, Preview);
        Assert.Throws<PackageRejectedException>(() => GamePackageInspector.Inspect(archive));
    }

    private static MemoryStream Archive(string manifest, params string[] files) =>
        ArchiveWithEmptyFile(manifest, null, files);

    private static MemoryStream ArchiveWithEmptyFile(string manifest, string? empty, params string[] files)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                if (name != empty) writer.Write(text);
            }

            Add("index.html", """<script src="ayrport.v2.js"></script>""");
            Add(GamePackageManifest.FileName, manifest);
            foreach (var file in files) Add(file, "demo");
        }
        stream.Position = 0;
        return stream;
    }

    [Theory]
    [InlineData("previews/ferry/INDEX.html")]
    [InlineData("previews/ferry/clip.webm")]
    [InlineData("previews/Ferry/index.html")]
    [InlineData("PREVIEWS/ferry/index.html")]
    [InlineData("previews/other/index.html")]
    [InlineData("previews/cover.jpg")]
    [InlineData("previews/ferry/api/index.html")]
    [InlineData("previews")]
    public void Preview_tree_must_match_the_release(string path)
    {
        using var stream = Archive(Manifest, path);
        Assert.Equal(PackageRejections.InvalidManifest,
            Assert.Throws<PackageRejectedException>(() => GamePackageInspector.Inspect(stream)).Code);
    }

    [Theory]
    [InlineData("previews/other/index.html")]
    [InlineData("previews/ferry/.env")]
    [InlineData("previews/ferry/ayrport-game.json")]
    [InlineData("previews/ferry/secret.json")]
    [InlineData("previews/ferry/secret.pem")]
    [InlineData("node_modules/web.js")]
    [InlineData("images/name.")]
    [InlineData("images/ name")]
    [InlineData("images/x%2fy")]
    [InlineData("main.js.map")]
    [InlineData("release-inventory.json/file.js")]
    [InlineData("Media/file.js")]
    public void Extra_files_are_checked_even_for_an_otherwise_complete_release(string path)
    {
        using var stream = Archive(Manifest, Preview, "media/icon.png", path);
        Assert.Throws<PackageRejectedException>(() => GamePackageInspector.Inspect(stream));
    }

    [Fact]
    public void Duplicate_keys_and_oversize_manifests_are_rejected()
    {
        foreach (var invalid in new[] { Manifest.Replace("\"slug\":", "\"slug\":\"fake\",\"slug\":"),
                     Manifest + new string(' ', GamePackageInspector.MaxManifestBytes) })
        {
            using var stream = Archive(invalid, Preview);
            Assert.Equal(PackageRejections.InvalidManifest,
                Assert.Throws<PackageRejectedException>(() => GamePackageInspector.Inspect(stream)).Code);
        }
    }

    [Fact]
    public async Task Verified_inventory_includes_only_submitted_files_and_checks_preview_membership_independently()
    {
        var root = Directory.CreateTempSubdirectory("ayrport-artifact-");
        try
        {
            var archivePath = Path.Combine(root.FullName, "upload.zip");
            var output = Path.Combine(root.FullName, "release");
            using var zip = Archive(Manifest, Preview, "previews/ferry/demo.webm");
            await File.WriteAllBytesAsync(archivePath, zip.ToArray());
            var package = await GamePackageProcessor.ProcessAsync(archivePath, output);
            var verified = await ProcessedOutputVerifier.VerifyAsync(output, package.ArchiveSha256);
            Assert.Equal(4, verified.Files.Count);
            Assert.DoesNotContain(verified.Files, file => file.Path == "ayrport.v2.js");
            Assert.Equal("ferry", Assert.Single(verified.Declarations.Artifact!.Previews).Slug);
            var sample = Assert.Single(verified.Declarations.Samples);
            Assert.Equal("clip", sample.Mode);
            Assert.Equal("ferry", sample.Slug);
            Assert.Equal(64, sample.PreviewDigest(Guid.NewGuid(), verified).Length);
            verified.Declarations.RequireCompatible(PublicationKinds.Game);
            Assert.Throws<PackageRejectedException>(() => verified.Declarations.RequireCompatible(PublicationKinds.Story));

            // The processor's file list agrees with disk, but its preview has no entrypoint.
            var missing = package.Files.Single(file => file.Path == Preview);
            File.Delete(Path.Combine(output, Preview));
            var altered = package with
            {
                Files = package.Files.Where(file => file.Path != Preview).ToList(),
                TotalBytes = package.TotalBytes - missing.Bytes
            };
            await File.WriteAllTextAsync(Path.Combine(output, "release-inventory.json"), JsonSerializer.Serialize(altered));
            var error = await Assert.ThrowsAsync<PackageRejectedException>(() =>
                ProcessedOutputVerifier.VerifyAsync(output, package.ArchiveSha256));
            Assert.Equal(PackageRejections.InvalidManifest, error.Code);
        }
        finally { root.Delete(recursive: true); }
    }
}
