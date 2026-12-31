using System.Reflection;
using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Publishing;

/// <summary>Each reason an upload fails says what to change, and has its section in the publishing guide.</summary>
public sealed class PackageRejectionsTests
{
    public static TheoryData<string> Codes =>
        [.. typeof(PackageRejections).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(code => code.IsLiteral).Select(code => (string)code.GetRawConstantValue()!)];

    [Theory]
    [MemberData(nameof(Codes))]
    public void Every_code_has_an_explanation_and_a_section_in_the_guide(string code)
    {
        var generic = PackageRejections.Explain("not-a-code");
        Assert.Equal(code == PackageRejections.InvalidPackage, PackageRejections.Explain(code) == generic);

        var guide = File.ReadAllText(Path.Combine(Repository.Root, "docs", "publishing.md"));
        Assert.Contains($"### `{code}`\n", guide);
    }

    [Fact]
    public void A_failed_upload_explains_itself_and_others_say_nothing()
    {
        var upload = new UploadView(Guid.NewGuid(), "Failed", 10, ErrorCode: PackageRejections.PrivateFile, ErrorPlace: "a.pem");
        Assert.StartsWith("“a.pem” has the name of a key", upload.Detail);
        Assert.StartsWith("The file breaks a rule of the Ayrport format (LIST-4), at “/title”.",
            (upload with { ErrorCode = PackageRejections.Refused, ErrorPlace = "/title", ErrorRule = "LIST-4" }).Detail);
        Assert.StartsWith("This title has version 1.2.0 already",
            (upload with { ErrorCode = PackageRejections.VersionExists, ErrorPlace = "1.2.0" }).Detail);
        Assert.Null((upload with { Status = "Ready", ErrorCode = null }).Detail);
    }

    /// <summary>What the trusted side decides, a processor can't say.</summary>
    [Fact]
    public void A_processor_reports_only_what_it_can_see_in_the_file() =>
        Assert.Equal(["package-refused", "package-damaged", "package-other-format", "package-too-large", "package-private-file"],
            PackageRejections.Codes);
}
