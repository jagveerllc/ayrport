using System.Formats.Tar;
using Ayrport.Api.Storage;
using Ayrport.Application.Media;
using Ayrport.Domain.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Media;

/// <summary>The trusted side's handling of processor runs and outputs, without a database.</summary>
public sealed class MediaPipelineTests : IDisposable
{
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "ayrport-media-pipeline-" + Guid.NewGuid().ToString("N"));

    public MediaPipelineTests() => Directory.CreateDirectory(scratch);

    public void Dispose() => Directory.Delete(scratch, recursive: true);

    [Fact]
    public async Task The_child_process_runner_processes_with_an_empty_environment_and_reports_rejections()
    {
        var runner = new ChildProcessMediaRunner(
            Options.Create(new ProcessingOptions
            {
                ProcessorPath = Path.Combine(AppContext.BaseDirectory, "Ayrport.Processor.dll")
            }),
            TestHostEnvironment.Development,
            new StoragePaths(Options.Create(new StorageOptions { Mode = StorageMode.Local, Root = scratch }),
                TestHostEnvironment.Development));
        var image = Path.Combine(scratch, "image");
        await File.WriteAllBytesAsync(image, TestImages.Jpeg(1280, 720));
        var svg = Path.Combine(scratch, "svg");
        await File.WriteAllTextAsync(svg, "<svg xmlns='http://www.w3.org/2000/svg'/>");

        await runner.RunAsync(image, Path.Combine(scratch, "image-out"), MediaProfile.Gallery, CancellationToken.None);
        await runner.RunAsync(svg, Path.Combine(scratch, "svg-out"), MediaProfile.Gallery, CancellationToken.None);

        var processed = await ProcessedMediaVerifier.VerifyAsync(Path.Combine(scratch, "image-out"),
            MediaProfile.Gallery, 1280, 720);
        Assert.Equal(["full", "preview", "thumb", "tile"], processed.Inventory!.Renditions.Select(r => r.Name));
        Assert.Equal(MediaRejectedException.Unsupported, (await ProcessedMediaVerifier.VerifyAsync(
            Path.Combine(scratch, "svg-out"), MediaProfile.Gallery, 0, 0)).RejectionCode);
        await File.WriteAllBytesAsync(svg, VectorGraphicTests.Mobile);
        var drawing = Path.Combine(scratch, "graphic");
        await runner.RunAsync(svg, drawing, MediaProfile.Svg, CancellationToken.None);
        var vector = await ProcessedMediaVerifier.VerifyAsync(drawing, MediaProfile.Svg, 200, 100,
            sourceFormat: ImageFormat.SvgAnim);
        Assert.Equal("svganim", vector.Inventory!.Format);
        // An existing output directory is a processing failure, never an overwrite.
        await Assert.ThrowsAsync<LocalProcessorFailedException>(() => runner.RunAsync(image, Path.Combine(scratch, "image-out"),
            MediaProfile.Gallery, CancellationToken.None));
    }

    [Fact]
    public async Task The_job_output_extractor_takes_only_the_expected_flat_files()
    {
        foreach (var svg in new[] { false, true })
        {
            string[] expected = [.. MediaRenditions.Gallery.Select(r => ProcessedMediaVerifier.FileName(r.Name, svg)), ProcessedMediaVerifier.InventoryFile];
            var valid = await TarAsync([.. expected.Select(name => (name, 100))]);
            var target = Directory.CreateDirectory(Path.Combine(scratch, "valid" + svg)).FullName;
            await MediaArtifactExtractor.ExtractAsync(valid, target);
            Assert.Equal(expected.Order(), Directory.EnumerateFiles(target).Select(Path.GetFileName).Order());
        }

        foreach (var entries in new[]
                 {
                     new[] { ("index.html", 10) },
                     [("../full.webp", 10)],
                     [("nested/full.webp", 10)],
                     [("full.webp", 10), ("full.webp", 10)],
                     [("full.webp", (int)WorkMediaLimits.MaxRenditionBytes + 1)]
                 })
        {
            var tar = await TarAsync(entries);
            var directory = Directory.CreateDirectory(Path.Combine(scratch, Guid.NewGuid().ToString("N"))).FullName;
            await Assert.ThrowsAsync<InvalidDataException>(() => MediaArtifactExtractor.ExtractAsync(tar, directory));
        }

        var link = Path.Combine(scratch, "link.tar");
        await using (var file = File.Create(link))
        await using (var writer = new TarWriter(file))
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, "full.webp")
                { LinkName = "/etc/passwd" });
        var linkTarget = Directory.CreateDirectory(Path.Combine(scratch, "link")).FullName;
        await Assert.ThrowsAsync<InvalidDataException>(() => MediaArtifactExtractor.ExtractAsync(link, linkTarget));
    }

    private async Task<string> TarAsync(params (string Name, int Bytes)[] entries)
    {
        var path = Path.Combine(scratch, Guid.NewGuid().ToString("N") + ".tar");
        await using var file = File.Create(path);
        await using var writer = new TarWriter(file);
        foreach (var (name, bytes) in entries)
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name)
                { DataStream = new MemoryStream(new byte[bytes]) });
        return path;
    }
}
