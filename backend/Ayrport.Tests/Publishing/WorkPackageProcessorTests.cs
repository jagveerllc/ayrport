using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Publishing;
using Ayrport.Tests.Format;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Publishing;

/// <summary>What the isolated check writes for a file: the files of its work, or why it refused it and nothing else.</summary>
public sealed class WorkPackageProcessorTests
{
    [Fact]
    public async Task Writes_the_exact_files_of_the_work_in_their_order()
    {
        var script = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("player.update(dt); ", 400)));
        var package = AyrBuilder.Work([("js/game.js", script), ("art/été 月 (1)@2x.png", [7]), ("empty.txt", [])],
            (name, data) => name.EndsWith(".js", StringComparison.Ordinal) ? AyrBuilder.Deflate(data) : null,
            unlisted: [("META-INF/proof.txt", [1])]);

        var files = CheckedFiles.Untar(await CheckedFiles.OutputAsync(package.ToArray()));

        Assert.Equal(["files/index.html", "files/cover.png", "files/js/game.js", "files/art/été 月 (1)@2x.png", "files/empty.txt"],
            files.Select(file => file.Name));
        Assert.Equal(AyrBuilder.Page, Encoding.UTF8.GetString(files[0].Data));
        Assert.Equal(script, files[2].Data);
        Assert.Empty(files[4].Data);
    }

    [Fact]
    public async Task The_source_part_is_checked_and_stays_in_the_file()
    {
        var right = CheckedFiles.Work(source: "the project"u8.ToArray());
        Assert.Equal(["files/index.html", "files/cover.png"],
            CheckedFiles.Untar(await CheckedFiles.OutputAsync(right)).Select(file => file.Name));

        // One letter of it is another one.
        right[right.AsSpan().IndexOf("the project"u8)]++;
        Assert.Equal((PackageRejections.Damaged, "source/main.txt"), await RefusalAsync(right));
    }

    [Theory]
    [InlineData("js/index.js.map", PackageRejections.PrivateFile, "“js/index.js.map” has the name of a key,")]
    [InlineData("config/.env", PackageRejections.PrivateFile, "“config/.env” has the name of a key,")]
    [InlineData("art/50%.png", PackageRejections.Refused, "The file breaks a rule of the Ayrport format (ZIP-12), at “art/50%.png”.")]
    [InlineData("__ayr/work.txt", PackageRejections.Refused,
        "The file breaks a rule of the Ayrport format (ZIP-15), at “__ayr/work.txt”.")]
    public async Task A_refused_file_is_named_to_the_publisher(string file, string code, string detail)
    {
        var rejection = await RejectionAsync(CheckedFiles.Work(files: (file, [1])));
        Assert.Equal((code, file), (rejection.Code, rejection.Place));
        Assert.StartsWith(detail, PackageRejections.Explain(rejection.Code, rejection.Place, rejection.Rule));
    }

    [Theory]
    [InlineData("title", "", PackageRejections.Refused)]
    [InlineData("format", "2.0", PackageRejections.OtherFormat)]
    public async Task A_contents_list_that_says_something_wrong_is_refused(string member, string value, string code) =>
        Assert.Equal(code, (await RefusalAsync(AyrBuilder.Work([], change: list => list[member] = value).ToArray())).Code);

    /// <summary>The files before it were written already.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task A_damaged_file_leaves_only_its_rejection(bool compressed)
    {
        var levels = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("level data ", 500)));
        var package = AyrBuilder.Work([("data.txt", levels)],
            // No Deflate data begins with this block.
            (name, _) => compressed && name == "data.txt" ? [0xFF, 1, 2, 3] : null,
            list =>
            {
                if (!compressed) ((JsonArray)list["files"]!)[2]!["sha256"] = new string('a', 64);
            }).ToArray();
        Assert.Equal((PackageRejections.Damaged, "data.txt"), await RefusalAsync(package));
    }

    [Theory, InlineData("no archive"), InlineData("half"), InlineData("nothing")]
    public async Task Bytes_that_are_no_package_are_refused(string what)
    {
        var right = CheckedFiles.Work();
        Assert.Equal(PackageRejections.Refused, (await RefusalAsync(what switch
        {
            "half" => right[..(right.Length / 2)], "nothing" => [], _ => "no archive"u8.ToArray()
        })).Code);
    }

    [Fact]
    public async Task A_work_with_more_files_than_every_reader_opens_is_too_large() =>
        Assert.Equal(PackageRejections.TooLarge, (await RefusalAsync(CheckedFiles.Work(
            files: [.. Enumerable.Range(0, 2000).Select(n => ($"data/{n}.txt", Array.Empty<byte>()))]))).Code);

    private static async Task<(string Code, string? Place)> RefusalAsync(byte[] file)
    {
        var rejection = await RejectionAsync(file);
        return (rejection.Code, rejection.Place);
    }

    /// <summary>The refusal, which is all that the TAR has.</summary>
    private static async Task<PackageRejection> RejectionAsync(byte[] file)
    {
        var only = Assert.Single(CheckedFiles.Untar(await CheckedFiles.OutputAsync(file)));
        Assert.Equal(PackageRejection.FileName, only.Name);
        return JsonSerializer.Deserialize<PackageRejection>(only.Data, JsonSerializerOptions.Web)!;
    }
}
