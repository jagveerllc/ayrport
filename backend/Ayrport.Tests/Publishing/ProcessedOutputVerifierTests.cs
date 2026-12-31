using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Publishing;

public sealed class ProcessedOutputVerifierTests
{
    [Fact]
    public async Task Reads_the_profile_from_verified_bytes_only()
    {
        var root = Output(("index.html", "<main>Good night</main>"),
            (GamePackageManifest.FileName, GamePackageInspectorTests.WebManifest));
        try
        {
            var inventory = Path.Combine(root, "release-inventory.json");
            var original = await File.ReadAllTextAsync(inventory);
            Assert.DoesNotContain("Declarations", original);
            await File.WriteAllTextAsync(inventory, original.Insert(1,
                """ "Declarations":{"RequiredKind":"game","Gamelets":[],"Story":null},"Gamelets":[{}], """));
            var package = await ProcessedOutputVerifier.VerifyAsync(root, ArchiveHash);
            Assert.Empty(package.Gamelets);
            Assert.Equal("play", package.Declarations.Artifact!.Action);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Rejects_invalid_contract_even_when_output_hashes_and_inventory_are_consistent()
    {
        var root = Path.Combine(Path.GetTempPath(), "ayrport-verifier-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var entries = new Dictionary<string, string>
            {
                ["ayrport-game.json"] = "{\"schemaVersion\":2,\"runtime\":\"native\",\"entrypoint\":\"index.html\"}",
                ["index.html"] = "<html>game</html>"
            };
            var files = new List<ProcessedFile>();
            foreach (var (name, content) in entries)
            {
                var bytes = Encoding.UTF8.GetBytes(content);
                await File.WriteAllBytesAsync(Path.Combine(root, name), bytes);
                files.Add(new(name, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes))));
            }
            var archiveHash = new string('a', 64);
            var package = new ProcessedPackage("index.html", archiveHash, files, files.Sum(f => f.Bytes));
            await File.WriteAllTextAsync(Path.Combine(root, "release-inventory.json"), JsonSerializer.Serialize(package));
            var refused = await Assert.ThrowsAsync<PackageRejectedException>(() =>
                ProcessedOutputVerifier.VerifyAsync(root, archiveHash));
            Assert.Equal(PackageRejections.InvalidManifest, refused.Code);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("index.html")]
    [InlineData("previews/start/index.html")]
    public async Task Rejects_empty_entry_documents_even_when_digests_match(string empty)
    {
        const string preview = "previews/start/index.html";
        var root = Output(("index.html", empty == "index.html" ? "" : "full"),
            (preview, empty == preview ? "" : "free"), (GamePackageManifest.FileName, """
            {"schemaVersion":3,"runtime":"web","entrypoint":"index.html",
             "previews":[{"slug":"start","title":"Start","durationSeconds":10,"mode":"clip"}]}
            """));
        try { await Assert.ThrowsAsync<PackageRejectedException>(() => ProcessedOutputVerifier.VerifyAsync(root, ArchiveHash)); }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Rejects_output_without_a_manifest_or_root_index()
    {
        var root = Output(("index.html", "<canvas></canvas>"), ("game.js", "run()"));
        try { await Assert.ThrowsAsync<PackageRejectedException>(() => ProcessedOutputVerifier.VerifyAsync(root, ArchiveHash)); }
        finally { Directory.Delete(root, recursive: true); }

        root = Output(("game.js", "run()"), ("other.js", "run()"));
        try { await Assert.ThrowsAnyAsync<Exception>(() => ProcessedOutputVerifier.VerifyAsync(root, ArchiveHash)); }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(PackageRejections.MissingIndex, PackageRejections.MissingIndex)]
    [InlineData(PackageRejections.TooManyFiles, PackageRejections.TooManyFiles)]
    [InlineData("Your account was hacked, call +1 555", PackageRejections.InvalidPackage)]
    [InlineData("invalid-package", PackageRejections.InvalidPackage)]
    public async Task A_rejection_reaches_the_publisher_only_as_a_known_code(string reported, string recorded)
    {
        var root = Path.Combine(Path.GetTempPath(), "ayrport-verifier-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, PackageRejection.FileName),
                JsonSerializer.Serialize(new PackageRejection(reported, "a\u202e\n.js"), ProcessedOutputVerifier.Json));
            var refused = await Assert.ThrowsAsync<PackageRejectedException>(() =>
                ProcessedOutputVerifier.VerifyAsync(root, ArchiveHash));
            // The name of a file is untrusted text.
            Assert.Equal((recorded, "a\ufffd\ufffd.js"), (refused.Code, refused.File));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task A_rejection_beside_a_release_or_too_large_is_malformed_output()
    {
        var root = Output(("index.html", "<canvas></canvas>"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, PackageRejection.FileName),
                "{\"code\":\"package-missing-index\"}");
            await Assert.ThrowsAsync<InvalidDataException>(() => ProcessedOutputVerifier.VerifyAsync(root, ArchiveHash));
        }
        finally { Directory.Delete(root, recursive: true); }

        root = Path.Combine(Path.GetTempPath(), "ayrport-verifier-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, PackageRejection.FileName),
                "{\"code\":\"package-missing-index\",\"pad\":\"" + new string('x', 5000) + "\"}");
            await Assert.ThrowsAsync<InvalidDataException>(() => ProcessedOutputVerifier.VerifyAsync(root, ArchiveHash));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"EntryPoint\":")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"EntryPoint\":\"index.html\"}")]
    [InlineData("{\"EntryPoint\":\"index.html\",\"Files\":[null]}")]
    [InlineData("{\"EntryPoint\":\"index.html\",\"Files\":[{\"Path\":\"index.html\"}]}")]
    public async Task A_broken_inventory_is_an_invalid_package_not_a_failure_to_retry(string inventory)
    {
        var root = Output(("index.html", "<canvas></canvas>"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "release-inventory.json"), inventory);
            await Assert.ThrowsAsync<InvalidDataException>(() => ProcessedOutputVerifier.VerifyAsync(root, ArchiveHash));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void The_inventory_limit_covers_every_package_within_the_documented_limits()
    {
        // The longest paths, in characters JSON escapes to six bytes each.
        var files = Enumerable.Range(0, GamePackageInspector.MaxFiles).Select(i => new ProcessedFile(
            RemotePackageProcessorTests.LongestPath(i),
            GamePackageInspector.MaxExpandedBytes, ArchiveHash)).ToList();
        var inventory = JsonSerializer.SerializeToUtf8Bytes(new ProcessedPackage("index.html", ArchiveHash, files,
            GamePackageInspector.MaxExpandedBytes));
        Assert.InRange(inventory.LongLength, ProcessedOutputVerifier.MaxInventoryBytes / 2,
            ProcessedOutputVerifier.MaxInventoryBytes);
    }

    private static readonly string ArchiveHash = new('a', 64);

    /// <summary>A consistent processor output of these files.</summary>
    private static string Output(params (string Name, string Content)[] entries)
    {
        var root = Path.Combine(Path.GetTempPath(), "ayrport-verifier-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var files = new List<ProcessedFile>();
        foreach (var (name, content) in entries)
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, name))!);
            File.WriteAllBytes(Path.Combine(root, name), bytes);
            files.Add(new(name, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes))));
        }
        File.WriteAllText(Path.Combine(root, "release-inventory.json"), JsonSerializer.Serialize(
            new ProcessedPackage("index.html", ArchiveHash, files, files.Sum(f => f.Bytes))));
        return root;
    }
}
