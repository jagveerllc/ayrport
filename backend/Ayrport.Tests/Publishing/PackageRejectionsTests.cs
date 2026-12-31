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
        var upload = new UploadView(Guid.NewGuid(), Guid.NewGuid(), "Failed", 10, null, PackageRejections.MissingIndex);
        Assert.Equal(PackageRejections.Explain(PackageRejections.MissingIndex), upload.Detail);
        Assert.Contains("“a.pem”", (upload with { ErrorCode = PackageRejections.PrivateFile, ErrorFile = "a.pem" }).Detail);
        Assert.Null((upload with { Status = "Ready", ErrorCode = null }).Detail);
    }
}
