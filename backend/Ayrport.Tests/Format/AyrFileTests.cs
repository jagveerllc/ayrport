using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using Ayrport.Format;

namespace Ayrport.Tests.Format;

/// <summary>What the test collection can't ask: how the contents are handed out, and the limits a caller chooses.</summary>
public sealed class AyrFileTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_entry_is_handed_out_as_it_was_packed(bool stored)
    {
        var data = Bytes(200_000);
        await using var file = AyrBuilder.Work([("a/data.txt", data), ("empty.txt", [])],
            stored ? null : (_, content) => AyrBuilder.Deflate(content));
        var opened = await AyrFile.OpenAsync(new ShortReads(file));

        var entry = opened.Find("a/data.txt")!;
        Assert.Equal(("text/plain", AyrBuilder.Sha256(data), 200_000L, stored),
            (entry.Type, entry.Sha256, entry.Size, entry.Stored));
        Assert.Equal(data, await ReadAsync(opened, "a/data.txt"));
        Assert.Empty(await ReadAsync(opened, "empty.txt"));
        Assert.Equal(["index.html", "cover.png", "a/data.txt", "empty.txt"], opened.Entries.Select(one => one.Name));
        Assert.Null(opened.Find("ayr.json"));
        Assert.Equal("A work", opened.Contents.GetProperty("title").GetString());
    }

    [Fact]
    public async Task A_part_of_a_stored_entry_is_a_part_of_the_file()
    {
        var data = Bytes(50_000);
        await using var file = AyrBuilder.Work([("film.txt", data)]);
        var opened = await AyrFile.OpenAsync(file);
        var entry = opened.Find("film.txt")!;

        await using var content = await opened.OpenAsync(entry);
        content.Seek(-100, SeekOrigin.End);
        var end = new byte[100];
        await content.ReadExactlyAsync(end);
        Assert.Equal(data[^100..], end);
        Assert.Equal(data[7..20], file.ToArray()[(int)(entry.Offset + 7)..(int)(entry.Offset + 20)]);
    }

    [Fact]
    public async Task The_fingerprint_is_that_of_the_contents_list()
    {
        JsonNode? list = null;
        await using var file = AyrBuilder.Work([], change: made => list = made);
        var opened = await AyrFile.OpenAsync(file);
        Assert.Equal(AyrBuilder.Sha256(Encoding.UTF8.GetBytes(list!.ToJsonString())), opened.Fingerprint);
    }

    [Fact]
    public async Task Nothing_of_a_changed_entry_is_handed_out_and_the_others_are()
    {
        await using var file = AyrBuilder.Work([("a.txt", Bytes(100_000)), ("b.txt", Bytes(10))],
            change: list => list["files"]![2]!["sha256"] = new string('0', 64));
        var opened = await AyrFile.OpenAsync(file);

        Assert.Equal(Bytes(10), await ReadAsync(opened, "b.txt"));
        foreach (var read in new Func<Task>[] { () => ReadAsync(opened, "a.txt"), () => opened.CompareAllAsync() })
        {
            var error = await Assert.ThrowsAsync<AyrException>(read);
            Assert.Equal((AyrAnswer.Damaged, "ZIP-20", "a.txt"), (error.Answer, error.Rule, error.Where));
        }
    }

    /// <summary>
    /// .NET's Deflate reader is silent about data that ends early and about bytes behind its end, so the reader finds out
    /// by itself. The sizes are around those of its buffers.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(8_187)]
    [InlineData(8_192)]
    [InlineData(65_536)]
    [InlineData(150_000)]
    public async Task Deflate_data_ends_with_its_last_byte(int size)
    {
        // Random bytes don't get smaller, so the packed size is about the same.
        var data = Bytes(size);
        var right = AyrBuilder.Deflate(data);
        Assert.Null(await PackedAsync(right));
        Assert.Equal(AyrAnswer.Damaged, await PackedAsync([.. right, 0]));
        Assert.Equal(AyrAnswer.Damaged, await PackedAsync([.. right, .. new byte[9_000]]));
        Assert.Equal(AyrAnswer.Damaged, await PackedAsync(right[..^1]));
        Assert.Equal(AyrAnswer.Damaged, await PackedAsync([]));

        async Task<AyrAnswer?> PackedAsync(byte[] packed)
        {
            await using var file = AyrBuilder.Work([("data.txt", data)],
                (name, _) => name == "data.txt" ? packed : null);
            var answer = await AyrFileTests.AnswerAsync(file);
            Assert.Equal(answer, await AyrFileTests.AnswerAsync(new ShortReads(file)));
            return answer;
        }
    }

    /// <summary>
    /// No byte of a file can change unnoticed but those that readers ignore, and nothing but an answer comes back: no
    /// other exception, whatever a record says.
    /// </summary>
    [Fact]
    public async Task Every_changed_byte_is_noticed()
    {
        await using var file = AyrBuilder.Work([("a.txt", Bytes(40))]);
        var bytes = file.ToArray();
        var ignored = new HashSet<int>();
        for (var at = 0; at < bytes.Length - 4; at++)
            // The versions, the time and the attributes, in the header of an entry and in the central directory.
            if (bytes.AsSpan(at, 4).SequenceEqual("PK\u0003\u0004"u8))
                ignored.UnionWith([at + 4, at + 5, .. Enumerable.Range(at + 10, 4)]);
            else if (bytes.AsSpan(at, 4).SequenceEqual("PK\u0001\u0002"u8))
                ignored.UnionWith([.. Enumerable.Range(at + 4, 4), .. Enumerable.Range(at + 12, 4), .. Enumerable.Range(at + 36, 6)]);
        Assert.Equal(5 * (6 + 14), ignored.Count);

        for (var at = 0; at < bytes.Length; at++)
            foreach (var bits in new byte[] { 0x01, 0x08, 0xFF })
            {
                bytes[at] ^= bits;
                Assert.True(await AnswerAsync(new MemoryStream(bytes)) is not null || ignored.Contains(at), $"Byte {at}");
                bytes[at] ^= bits;
            }
        for (var length = 0; length < bytes.Length; length++)
            Assert.Equal(AyrAnswer.Refuse, await AnswerAsync(new MemoryStream(bytes, 0, length)));
        Assert.Equal(AyrAnswer.Refuse, await AnswerAsync(new MemoryStream([.. bytes, 0])));
        Assert.Null(await AnswerAsync(new MemoryStream(bytes)));
    }

    /// <summary>
    /// A later version may have other rules for a ZIP. So its version is the answer as soon as the first two entries are
    /// found, whatever is wrong with the others (VER-2).
    /// </summary>
    [Fact]
    public async Task A_later_version_is_told_before_faults_in_other_entries()
    {
        await using var file = AyrBuilder.Build(new JsonObject { ["format"] = "1.0" }, [("a.txt", Bytes(40))]);
        Assert.Equal(AyrAnswer.Version, await AnswerAsync(file));
        var bytes = file.ToArray();
        var header = bytes.AsSpan().LastIndexOf("PK\u0003\u0004"u8);
        foreach (var at in new[] { header, header + 26, bytes.Length - 12 }) // its signature, its name's length, the count
        {
            bytes[at]++;
            Assert.Equal(AyrAnswer.Version, await AnswerAsync(new MemoryStream(bytes)));
        }
        bytes[bytes.AsSpan().IndexOf("PK\u0001\u0002"u8)]++; // the central directory
        Assert.Equal(AyrAnswer.Refuse, await AnswerAsync(new MemoryStream(bytes)));
    }

    /// <summary>65,535 in the end record means that the number is in a record of ZIP64 (ZIP-9), whatever a caller's limits are.</summary>
    [Theory]
    [InlineData(65_534, null)]
    [InlineData(65_535, AyrAnswer.Refuse)]
    public async Task The_number_of_ZIP64_is_no_number_of_entries(int count, AyrAnswer? answer)
    {
        await using var small = AyrBuilder.Work([]);
        var others = count - (await AyrFile.OpenAsync(small)).Entries.Count - 2;
        await using var file = AyrBuilder.Work([],
            unlisted: Enumerable.Range(0, others).Select(number => ($"META-INF/{number}", Array.Empty<byte>())));
        Assert.Equal(answer, await AnswerAsync(file, new AyrLimits(Entries: 100_000)));
    }

    /// <summary>A .NET with a later Unicode needs more in <c>Names.Newer</c>.</summary>
    [Fact]
    public void Names_have_the_characters_of_Unicode_15_1() =>
        // 149,813 characters, 65 controls and 137,468 for private use.
        Assert.Equal(287_346, Enumerable.Range(0, 0x110000).Where(Rune.IsValid).Count(value => Names.IsKnown(new(value))));

    [Fact]
    public async Task A_long_name_is_refused_also_where_no_list_has_it()
    {
        await using var right = AyrBuilder.Work([], unlisted: [("META-INF/" + new string('a', 231), [])]);
        Assert.Null(await AnswerAsync(right));
        await using var wrong = AyrBuilder.Work([], unlisted: [("META-INF/" + new string('a', 232), [])]);
        Assert.Equal(AyrAnswer.Refuse, await AnswerAsync(wrong));
    }

    [Fact]
    public async Task Unpacking_stops_at_the_size_that_the_file_says()
    {
        await using var file = new ShortReads(File.OpenRead(
            Path.Combine(Repository.Root, "test", "fixtures", "ayr-format", "files", "zip-18-bomb.ayr")));
        var opened = await AyrFile.OpenAsync(file);
        var before = file.BytesRead;
        await Assert.ThrowsAsync<AyrException>(() => ReadAsync(opened, "text.txt"));
        Assert.InRange(file.BytesRead - before, 1, opened.Find("text.txt")!.PackedSize / 2);
    }

    [Fact]
    public async Task An_entry_is_compared_once()
    {
        await using var file = new ShortReads(AyrBuilder.Work([("a.txt", Bytes(5_000))]));
        var opened = await AyrFile.OpenAsync(file);
        await opened.CompareAllAsync();
        var before = file.BytesRead;
        Assert.Equal(Bytes(5_000), await ReadAsync(opened, "a.txt"));
        Assert.Equal(5_000, file.BytesRead - before);
    }

    [Fact]
    public async Task A_caller_chooses_the_limits()
    {
        await using var file = AyrBuilder.Work([("a.txt", Bytes(5_000))],
            (_, content) => AyrBuilder.Deflate(content));
        var unpacked = 31 + 5_000 + (await AyrFile.OpenAsync(file)).Entries.Where(entry => entry.Name != "a.txt")
            .Sum(entry => entry.Size) + ListBytes(file);
        var exact = new AyrLimits(file.Length, 5, 5_000, unpacked);
        await AyrFile.OpenAsync(file, exact);

        foreach (var less in new[] { exact with { File = file.Length - 1 }, exact with { Entries = 4 },
            exact with { Entry = 4_999 }, exact with { Unpacked = unpacked - 1 } })
        {
            var error = await Assert.ThrowsAsync<AyrException>(() => AyrFile.OpenAsync(file, less));
            Assert.Equal((AyrAnswer.Size, "ZIP-17"), (error.Answer, error.Rule));
        }
    }

    [Fact]
    public async Task What_is_in_no_list_is_never_handed_out()
    {
        await using var file = AyrBuilder.Work([], unlisted: [("META-INF/proof.txt", Bytes(9))]);
        var opened = await AyrFile.OpenAsync(file);
        await opened.CompareAllAsync();
        var entry = opened.Find("META-INF/proof.txt")!;
        Assert.Null(entry.Sha256);
        await Assert.ThrowsAsync<ArgumentException>(() => opened.OpenAsync(entry));
    }

    [Fact]
    public async Task The_source_part_is_compared_with_its_own_list()
    {
        var project = Bytes(3_000);
        var list = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["kind"] = "web",
            ["files"] = new JsonArray(new JsonObject
                { ["path"] = "main.txt", ["size"] = project.Length, ["sha256"] = AyrBuilder.Sha256(project) }),
        }.ToJsonString());
        MemoryStream Pack(byte[] main) => AyrBuilder.Work([], (_, content) => AyrBuilder.Deflate(content),
            contents => contents["source"] = new JsonObject { ["sha256"] = AyrBuilder.Sha256(list) },
            unlisted: [("source/source.json", list), ("source/main.txt", main)]);

        await using var right = Pack(project);
        var opened = await AyrFile.OpenAsync(right);
        await opened.CompareAllAsync();
        Assert.Equal(project, await ReadAsync(opened, "source/main.txt"));
        Assert.Equal(list, await ReadAsync(opened, "source/source.json"));
        Assert.Null(opened.Find("source/main.txt")!.Type);

        project[^1] ^= 1;
        await using var changed = Pack(project);
        var error = await Assert.ThrowsAsync<AyrException>(async () =>
            await (await AyrFile.OpenAsync(changed)).CompareAllAsync());
        Assert.Equal((AyrAnswer.Damaged, "source/main.txt"), (error.Answer, error.Where));
    }

    [Fact]
    public async Task Reading_can_be_canceled()
    {
        await using var file = AyrBuilder.Work([("a.txt", Bytes(100))]);
        var opened = await AyrFile.OpenAsync(file);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AyrFile.OpenAsync(file, ct: new(canceled: true)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opened.CompareAllAsync(new(canceled: true)));
    }

    /// <summary>Why the file isn't opened or an entry is damaged, or null.</summary>
    private static async Task<AyrAnswer?> AnswerAsync(Stream file, AyrLimits? limits = null)
    {
        try { await (await AyrFile.OpenAsync(file, limits)).CompareAllAsync(); }
        catch (AyrException error) { return error.Answer; }
        return null;
    }

    private static async Task<byte[]> ReadAsync(AyrFile file, string name)
    {
        await using var content = await file.OpenAsync(file.Find(name)!);
        using var all = new MemoryStream();
        await content.CopyToAsync(all);
        return all.ToArray();
    }

    private static byte[] Bytes(int count)
    {
        var bytes = new byte[count];
        new Random(count).NextBytes(bytes);
        return bytes;
    }

    /// <summary>The size of the second entry, which isn't among those that a reader hands out.</summary>
    private static int ListBytes(MemoryStream file) =>
        BinaryPrimitives.ReadInt32LittleEndian(file.ToArray().AsSpan(69 + 22));

    /// <summary>A file that gives a few bytes at a time, as one that comes over a network does.</summary>
    private sealed class ShortReads(Stream file) : Stream
    {
        private int _turn;

        public long BytesRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var read = file.Read(buffer[..Math.Min(buffer.Length, 1 + _turn++ * 37 % 900)]);
            BytesRead += read;
            return read;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }

        public override long Position { get => file.Position; set => file.Position = value; }
        public override long Length => file.Length;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Seek(long offset, SeekOrigin origin) => file.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) => file.Dispose();
    }
}
