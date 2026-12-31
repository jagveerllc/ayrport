using System.Text;
using System.Text.Json.Nodes;
using Ayrport.Format;
using Xunit;

namespace Ayrport.Tests.Format;

/// <summary>What Ayrport packs for a maker is what its own strict reader opens.</summary>
public sealed class AyrPackTests
{
    private const string List = """
        {
          "id": "3b1f8a52-7c4e-4d0a-9f26-5e8c1a7d4b90", "version": "1.0.0", "title": "Mond & <Meer>",
          "description": "What it is.", "language": "en", "creators": [{ "name": "Mara Example" }],
          "cover": { "file": "cover.png", "alt": "A white circle" }, "entry": "index.html?level=1", "example.com:mood": "calm",
          "files": [{ "path": "z.txt", "description": "Said by the maker" }, { "path": "gone.txt" }]
        }
        """;

    private static AyrPart Text(string name, string content) => AyrPart.Of(name, Encoding.UTF8.GetBytes(content));

    private static AyrPart[] Work(string list = List, params AyrPart[] more) =>
        [Text("z.txt", new string('z', 5000)), Text("index.html", AyrBuilder.Page), AyrPart.Of("cover.png", [1, 2, 3]),
            AyrPart.Of("empty.txt", []), AyrPart.Of("sound.wav", new byte[4000]), Text("ayr.json", list), .. more];

    [Fact]
    public async Task FillsInOnlyWhatAProgramKnows()
    {
        using var packed = new MemoryStream();
        var file = await AyrPack.WriteAsync(Work(), packed);
        await file.CompareAllAsync();

        var list = JsonNode.Parse(file.Contents.GetRawText())!;
        Assert.Equal("1.0", (string?)list["format"]);
        Assert.Equal("Mond & <Meer>", (string?)list["title"]);
        Assert.Equal("calm", (string?)list["example.com:mood"]);
        Assert.Equal("unknown", (string?)list["content"]!["audience"]);
        Assert.Equal("""["unknown"]""", list["accessibility"]!["hazards"]!.ToJsonString());
        Assert.Equal(["z.txt", "cover.png", "empty.txt", "index.html", "sound.wav"],
            list["files"]!.AsArray().Select(item => (string?)item!["path"]));
        Assert.Equal("Said by the maker", (string?)list["files"]![0]!["description"]);
        Assert.Equal("text/plain", file.Find("z.txt")!.Type);
        Assert.False(file.Find("z.txt")!.Stored);
        Assert.True(file.Find("sound.wav")!.Stored);
    }

    [Fact]
    public async Task AFinishedWorkKeepsItsFingerprint()
    {
        using var packed = new MemoryStream();
        using var again = new MemoryStream();
        var first = await AyrPack.WriteAsync(Work(), packed);
        var list = await new StreamReader(await first.OpenContentsAsync()).ReadToEndAsync();
        var second = await AyrPack.WriteAsync(Work(list), again);

        Assert.Equal(first.Fingerprint, second.Fingerprint);
        Assert.Equal(packed.ToArray(), again.ToArray());
    }

    [Fact]
    public async Task LeavingOutTheSourceKeepsTheFingerprint()
    {
        using var packed = new MemoryStream();
        using var without = new MemoryStream();
        var whole = await AyrPack.WriteAsync(Work(List, Text("source/source.json", """{ "kind": "web" }"""),
            Text("source/main.ts", new string('m', 3000))), packed);
        await whole.CompareAllAsync();
        await AyrPack.WriteWithoutSourceAsync(whole, packed, without);
        var file = await AyrFile.OpenAsync(without);
        await file.CompareAllAsync();

        Assert.NotNull(whole.Find("source/main.ts"));
        Assert.Null(file.Find("source/main.ts"));
        Assert.Equal(whole.Fingerprint, file.Fingerprint);
        Assert.True(without.Length < packed.Length);
    }

    [Theory]
    [InlineData("""{ "title": "Nothing else" }""", "LIST-2")]
    [InlineData("""{ "title": "Twice", "title": "Twice" }""", "LIST-1")]
    public async Task RefusesWhatIsNoWork(string list, string rule)
    {
        using var packed = new MemoryStream();
        Assert.Equal(rule, (await Assert.ThrowsAsync<AyrException>(() => AyrPack.WriteAsync(Work(list), packed))).Rule);
    }

    [Fact]
    public async Task RefusesNamesThatDontWorkEverywhere()
    {
        using var packed = new MemoryStream();
        Assert.Equal("ZIP-14", (await Assert.ThrowsAsync<AyrException>(() =>
            AyrPack.WriteAsync(Work(List, Text("Index.html", "")), packed))).Rule);
    }
}
