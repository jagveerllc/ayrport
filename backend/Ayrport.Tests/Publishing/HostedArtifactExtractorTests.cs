using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Publishing;

public sealed class HostedArtifactExtractorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Real_processor_style_tar_extracts_and_verifies_exact_inventory(bool pageAlone)
    {
        var root = TempRoot();
        try
        {
            var source = Path.Combine(root, "source");
            var target = Path.Combine(root, "target");
            var tarPath = Path.Combine(root, "validated.tar");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(target);
            var entries = new Dictionary<string, string>
            {
                ["ayrport-game.json"] = "{\"schemaVersion\":2,\"runtime\":\"web\",\"entrypoint\":\"index.html\"}",
                ["index.html"] = "<html>game</html>",
                ["index.js"] = "game();",
                ["index.wasm"] = "wasm",
                ["index.pck"] = "pck"
            };
            if (pageAlone)
            {
                entries.Remove("index.js");
                entries.Remove("index.wasm");
                entries.Remove("index.pck");
            }
            var files = new List<ProcessedFile>();
            foreach (var (name, content) in entries)
            {
                var bytes = Encoding.UTF8.GetBytes(content);
                await File.WriteAllBytesAsync(Path.Combine(source, name), bytes);
                files.Add(new ProcessedFile(name, bytes.Length,
                    Convert.ToHexStringLower(SHA256.HashData(bytes))));
            }
            var archiveSha = new string('a', 64);
            var inventory = new ProcessedPackage("index.html", archiveSha, files,
                files.Sum(f => f.Bytes));
            await File.WriteAllTextAsync(Path.Combine(source, "release-inventory.json"),
                JsonSerializer.Serialize(inventory));
            await using (var output = File.Create(tarPath))
            await using (var writer = new TarWriter(output, leaveOpen: true))
            {
                await writer.WriteEntryAsync(Path.Combine(source, "release-inventory.json"),
                    "release-inventory.json");
                foreach (var file in files)
                    await writer.WriteEntryAsync(Path.Combine(source, file.Path), file.Path);
            }

            await HostedArtifactExtractor.ExtractAsync(tarPath, target);
            var verified = await ProcessedOutputVerifier.VerifyAsync(target, archiveSha);
            Assert.Equal(files.Count, verified.Files.Count);
            Assert.Equal("<html>game</html>", await File.ReadAllTextAsync(Path.Combine(target, "index.html")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("images", "images/icon.png")]
    [InlineData("images/icon.png", "IMAGES")]
    public async Task A_file_cannot_also_be_a_directory(string first, string second)
    {
        var root = TempRoot();
        try
        {
            var archive = Path.Combine(root, "output.tar");
            await using (var output = File.Create(archive))
            await using (var writer = new TarWriter(output))
                foreach (var name in new[] { first, second })
                    await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name)
                        { DataStream = new MemoryStream([42]) });
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                HostedArtifactExtractor.ExtractAsync(archive, Path.Combine(root, "target")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task Rejects_symlink_and_duplicate_entries()
    {
        var root = TempRoot();
        try
        {
            var symlinkTar = Path.Combine(root, "symlink.tar");
            await using (var output = File.Create(symlinkTar))
            await using (var writer = new TarWriter(output, leaveOpen: true))
            {
                var link = new PaxTarEntry(TarEntryType.SymbolicLink, "index.html")
                { LinkName = "/etc/passwd" };
                await writer.WriteEntryAsync(link);
            }
            var target = Path.Combine(root, "target-a");
            Directory.CreateDirectory(target);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                HostedArtifactExtractor.ExtractAsync(symlinkTar, target));
            Assert.Empty(Directory.EnumerateFileSystemEntries(target));

            var duplicateTar = Path.Combine(root, "duplicate.tar");
            var source = Path.Combine(root, "source.txt");
            await File.WriteAllTextAsync(source, "same file");
            await using (var output = File.Create(duplicateTar))
            await using (var writer = new TarWriter(output, leaveOpen: true))
            {
                await writer.WriteEntryAsync(source, "index.html");
                await writer.WriteEntryAsync(source, "index.html");
            }
            target = Path.Combine(root, "target-b");
            Directory.CreateDirectory(target);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                HostedArtifactExtractor.ExtractAsync(duplicateTar, target));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>
    /// Bytes that aren't a whole TAR are a rejected output (recorded as invalid, so its Job is deleted), not an
    /// exception the processing worker would retry every few seconds for ever.
    /// </summary>
    [Theory]
    [InlineData("package", "garbage")]
    [InlineData("package", "truncated")]
    [InlineData("media", "garbage")]
    [InlineData("media", "truncated")]
    public async Task A_malformed_or_truncated_tar_is_invalid_data(string kind, string damage)
    {
        var root = TempRoot();
        try
        {
            var tarPath = Path.Combine(root, "output.tar");
            if (damage == "garbage")
                await File.WriteAllTextAsync(tarPath, "not a tar");
            else
            {
                var source = Path.Combine(root, kind == "media" ? "full.webp" : "index.html");
                await File.WriteAllBytesAsync(source, new byte[4096]);
                await using (var output = File.Create(tarPath))
                await using (var writer = new TarWriter(output, leaveOpen: true))
                    await writer.WriteEntryAsync(source, Path.GetFileName(source));
                var whole = await File.ReadAllBytesAsync(tarPath);
                await File.WriteAllBytesAsync(tarPath, whole[..700]);
            }
            var target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            await Assert.ThrowsAsync<InvalidDataException>(() => kind == "media"
                ? MediaArtifactExtractor.ExtractAsync(tarPath, target)
                : HostedArtifactExtractor.ExtractAsync(tarPath, target));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string TempRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "ayrport-tar-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
