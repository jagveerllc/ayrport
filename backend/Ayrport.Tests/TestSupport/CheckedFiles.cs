using System.Collections.Concurrent;
using System.Formats.Tar;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Api.Storage;
using Ayrport.Application.Media;
using Ayrport.Processor;
using Ayrport.Tests.Format;

namespace Ayrport.Tests.TestSupport;

/// <summary><c>.ayr</c> files and what the isolated check makes of them, for tests of what the server does then.</summary>
internal static class CheckedFiles
{
    /// <summary>A small right file. With a cover it has a second picture, which is its cover instead of the three bytes.</summary>
    /// <param name="source">What its source part has as <c>source/main.txt</c>.</param>
    public static byte[] Work(Guid? id = null, string version = "1.0.0", string title = "A work", byte[]? cover = null,
        byte[]? source = null, params (string Name, byte[] Data)[] files)
    {
        var sources = source is null ? null : JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind = "web", files = new[] { new { path = "main.txt", size = source.Length, sha256 = AyrBuilder.Sha256(source) } }
        });
        return AyrBuilder.Work(cover is null ? files : [("art.png", cover), .. files], change: list =>
        {
            (list["version"], list["title"]) = (version, title);
            if (id is { } own) list["id"] = own.ToString();
            if (cover is not null) list["cover"]!["file"] = "art.png";
            if (sources is not null) list["source"] = new JsonObject { ["sha256"] = AyrBuilder.Sha256(sources) };
        }, unlisted: sources is null ? null : [("source/source.json", sources), ("source/main.txt", source!)]).ToArray();
    }

    /// <summary>The TAR that the processor writes for this file.</summary>
    public static async Task<byte[]> OutputAsync(byte[] file)
    {
        var scratch = Directory.CreateTempSubdirectory("ayrport-check-").FullName;
        try
        {
            using var tar = new MemoryStream();
            await WorkPackageProcessor.ProcessAsync(new MemoryStream(file), tar, scratch);
            return tar.ToArray();
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    /// <summary>A TAR of these files, as a processor that somebody took over could write it.</summary>
    public static byte[] Tar(params (string Name, byte[] Data)[] files)
    {
        using var stream = new MemoryStream();
        using (var writer = new TarWriter(stream, leaveOpen: true))
            foreach (var (name, data) in files)
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(data) });
        return stream.ToArray();
    }

    public static List<(string Name, byte[] Data)> Untar(byte[] tar)
    {
        using var reader = new TarReader(new MemoryStream(tar));
        var files = new List<(string, byte[])>();
        while (reader.GetNextEntry() is { } entry)
        {
            using var data = new MemoryStream();
            entry.DataStream?.CopyTo(data);
            files.Add((entry.Name, data.ToArray()));
        }
        return files;
    }

    /// <summary>What the trusted side takes of this file. The files of the work are in <c>files</c> in the folder afterwards.</summary>
    /// <param name="output">The processor's TAR, when it isn't the right one.</param>
    public static async Task<TakenWork> TakeAsync(string folder, byte[] file, byte[]? output = null, string? sha256 = null)
    {
        var (tar, original) = (Path.Combine(folder, "output.tar"), Path.Combine(folder, "upload.ayr"));
        await File.WriteAllBytesAsync(tar, output ?? await OutputAsync(file));
        await File.WriteAllBytesAsync(original, file);
        return await ProcessorOutput.TakeAsync(tar, original, sha256 ?? AyrBuilder.Sha256(file), Path.Combine(folder, "files"),
            Path.Combine(folder, "work.ayr"));
    }
}

/// <summary>Where pictures wait to be made ready, in memory. Nothing makes them.</summary>
internal sealed class KeptPictures : IWorkMediaStorage
{
    public ConcurrentDictionary<Guid, byte[]> Sources { get; } = [];
    public bool CanUpload { get; set; } = true;
    public bool CanRead => true;

    public Task SaveSourceAsync(Guid mediaId, ReadOnlyMemory<byte> content, CancellationToken ct = default)
    {
        Assert.True(Sources.TryAdd(mediaId, content.ToArray()));
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid mediaId, CancellationToken ct = default)
    {
        Sources.TryRemove(mediaId, out _);
        return Task.CompletedTask;
    }

    public Task CopyRenditionAsync(Guid mediaId, string rendition, Stream destination, CancellationToken ct = default, bool svg = false) =>
        throw new NotSupportedException();
}
