using System.Formats.Tar;
using System.Text;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Format;
using Ayrport.Tests.Format;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Publishing;

/// <summary>
/// What the trusted side takes from the isolated check (<see cref="ProcessorOutput"/>). A stranger's file may have taken the
/// processor over, so only the uploaded file's own contents list says which files there are and what is in them.
/// </summary>
public sealed class ProcessorOutputTests : IDisposable
{
    private static readonly byte[] Script = Encoding.UTF8.GetBytes("game();");
    private static readonly byte[] Upload = CheckedFiles.Work(files: [("js/game.js", Script), ("art/été 月 (1)@2x.png", [7])]);

    private readonly string folder = Directory.CreateTempSubdirectory("ayrport-output-").FullName;

    private string Files => Path.Combine(folder, "files");

    [Fact]
    public async Task The_files_of_the_work_are_taken_with_what_the_contents_list_says_of_them()
    {
        var taken = await CheckedFiles.TakeAsync(folder, Upload);

        Assert.Equal(["index.html", "cover.png", "js/game.js", "art/été 月 (1)@2x.png"], taken.Work.Files.Select(file => file.Path));
        Assert.Equal(new ReleaseFile("js/game.js", Script.Length, AyrBuilder.Sha256(Script), "text/plain"), taken.Work.Files[2]);
        Assert.Equal(Script, await File.ReadAllBytesAsync(Path.Combine(Files, "js", "game.js")));
        Assert.Equal((AyrBuilder.Sha256(Upload), (long)Upload.Length, 0L),
            (taken.Work.Sha256, taken.Work.PackageBytes, taken.Work.SourceBytes));
        Assert.Equal((Path.Combine(folder, "upload.ayr"), null), (taken.Package, taken.Source));
        Assert.Equal((await AyrFile.OpenAsync(new MemoryStream(Upload))).Fingerprint, taken.Work.Fingerprint);
        Assert.Equal("A work", WorkContents.Read(taken.Work.Contents).Title);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task What_only_editors_or_nobody_gets_is_left_out_of_the_package_that_people_download(bool source)
    {
        var upload = source
            ? CheckedFiles.Work(source: new byte[5000])
            : AyrBuilder.Work([], unlisted: [("META-INF/proof.txt", [1])]).ToArray();

        var taken = await CheckedFiles.TakeAsync(folder, upload);

        Assert.Equal(Path.Combine(folder, "work.ayr"), taken.Package);
        await using var package = File.OpenRead(taken.Package);
        var work = await AyrFile.OpenAsync(package);
        Assert.Equal(["index.html", "cover.png"], work.Entries.Select(entry => entry.Name));
        // The same version: people can compare the two.
        Assert.Equal(taken.Work.Fingerprint, work.Fingerprint);
        Assert.Equal(package.Length, taken.Work.PackageBytes);
        // The file with the source part is kept as it came, and counts for what the workspace stores.
        Assert.Equal((source ? Path.Combine(folder, "upload.ayr") : null, source ? upload.Length : 0L),
            (taken.Source, taken.Work.SourceBytes));
        Assert.Equal(taken.Work.Files.Sum(file => file.Bytes) + taken.Work.SourceBytes, taken.Work.Bytes);
        Assert.False(Directory.Exists(Path.Combine(Files, "source")));
    }

    public static TheoryData<string> Wrong => new()
    {
        "changed", "longer", "missing", "additional", "twice", "renamed", "outside", "absolute", "other folder", "source part",
        "nothing", "garbage",
        "truncated", "a link", "a rejection behind the files"
    };

    [Theory, MemberData(nameof(Wrong))]
    public async Task Output_that_isnt_exactly_what_the_contents_list_promises_is_refused(string how)
    {
        var right = await CheckedFiles.OutputAsync(Upload);
        var files = CheckedFiles.Untar(right);
        var page = files[0];
        byte[] Without(params (string, byte[])[] instead) => CheckedFiles.Tar([.. files.Skip(1), .. instead]);
        var output = how switch
        {
            "changed" => Without((page.Name, Encoding.UTF8.GetBytes(AyrBuilder.Page.Replace("work", "WORK")))),
            "longer" => Without((page.Name, [.. page.Data, 0])),
            "missing" => Without(),
            "additional" => Without(page, ("files/more.html", page.Data)),
            "twice" => Without(page, page),
            "renamed" => Without(("files/INDEX.html", page.Data)),
            "outside" => Without(page, ("files/../../more.html", page.Data)),
            "absolute" => Without(("/files/index.html", page.Data)),
            "other folder" => Without(("index.html", page.Data)),
            "source part" => Without(page, ("files/source/source.json", page.Data)),
            "nothing" => [],
            "garbage" => Encoding.UTF8.GetBytes("not a tar"),
            "truncated" => right[..700],
            "a link" => Link(page.Name),
            _ => Without(page, (PackageRejection.FileName, """{"code":"package-damaged"}"""u8.ToArray())),
        };

        await Assert.ThrowsAsync<InvalidDataException>(() => CheckedFiles.TakeAsync(folder, Upload, output));

        Assert.False(File.Exists(Path.Combine(folder, "more.html")));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(folder)!, "more.html")));
    }

    [Fact]
    public async Task An_upload_that_changed_since_it_was_stored_is_refused() =>
        await Assert.ThrowsAsync<InvalidDataException>(() => CheckedFiles.TakeAsync(folder, Upload, sha256: new string('a', 64)));

    /// <summary>The processor can fail only its own upload, and only with an answer of a known form.</summary>
    [Theory]
    [InlineData("""{"code":"package-refused","rule":"LIST-4","place":"/title"}""", PackageRejections.Refused, "/title", "LIST-4")]
    [InlineData("""{"code":"package-private-file","place":"keys/a\nb.pem"}""", PackageRejections.PrivateFile, "keys/a\uFFFDb.pem", null)]
    [InlineData("""{"code":"package-refused","rule":"Call +1 555 0100"}""", PackageRejections.Refused, null, null)]
    [InlineData("""{"code":"Call +1 555 0100 to unlock your game"}""", PackageRejections.InvalidPackage, null, null)]
    // What only the trusted side decides.
    [InlineData("""{"code":"title-limit"}""", PackageRejections.InvalidPackage, null, null)]
    [InlineData("""{}""", PackageRejections.InvalidPackage, null, null)]
    public async Task A_refusal_is_taken_with_a_known_code_only(string rejection, string code, string? place, string? rule)
    {
        var refused = await Assert.ThrowsAsync<PackageRejectedException>(() => CheckedFiles.TakeAsync(folder, Upload,
            CheckedFiles.Tar((PackageRejection.FileName, Encoding.UTF8.GetBytes(rejection)))));

        Assert.Equal((code, place, rule), (refused.Code, refused.Place, refused.Rule));
        Assert.False(Directory.Exists(Files));
    }

    [Theory, InlineData("too long"), InlineData("no json"), InlineData("null")]
    public async Task A_refusal_that_cant_be_read_is_an_invalid_output(string how)
    {
        var rejection = how == "too long" ? $$"""{"code":"package-refused","place":"{{new string('a', 5000)}}"}""" : how;
        await Assert.ThrowsAsync<InvalidDataException>(() => CheckedFiles.TakeAsync(folder, Upload,
            CheckedFiles.Tar((PackageRejection.FileName, Encoding.UTF8.GetBytes(rejection)))));
    }

    /// <summary>A processor that somebody took over could say that a wrong file is right.</summary>
    [Fact]
    public async Task A_file_that_breaks_the_format_is_refused_whatever_the_processor_says()
    {
        var wrong = AyrBuilder.Work([], change: list => list["entry"] = "missing.html").ToArray();
        var refused = await Assert.ThrowsAsync<PackageRejectedException>(() => CheckedFiles.TakeAsync(folder, wrong,
            CheckedFiles.Tar(("files/index.html", Encoding.UTF8.GetBytes(AyrBuilder.Page)), ("files/cover.png", [1, 2, 3]))));
        Assert.Equal(PackageRejections.Refused, refused.Code);
        Assert.NotNull(refused.Rule);
    }

    /// <summary>
    /// Bytes that aren't a whole TAR are a rejected output (recorded as invalid, so its Job is deleted), not an
    /// exception the processing worker would retry every few seconds for ever.
    /// </summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_malformed_or_truncated_tar_of_pictures_is_invalid_data(bool truncated)
    {
        var tar = Path.Combine(folder, "output.tar");
        await File.WriteAllBytesAsync(tar, truncated ? CheckedFiles.Tar(("full.webp", new byte[4096]))[..700] : "not a tar"u8.ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            MediaArtifactExtractor.ExtractAsync(tar, Directory.CreateDirectory(Files).FullName));
    }

    private static byte[] Link(string name)
    {
        using var stream = new MemoryStream();
        using (var writer = new TarWriter(stream, leaveOpen: true))
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, name) { LinkName = "/etc/passwd" });
        return stream.ToArray();
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
