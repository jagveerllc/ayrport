using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Publishing;

/// <summary>What the files of a release may be called.</summary>
public sealed class PackagePathTests
{
    [Theory]
    [InlineData("sprite@2x.png")]
    [InlineData("été.png")]
    [InlineData("月/満月 (1).ogg")]
    [InlineData("वन.svg")]
    [InlineData("🌊.webp")]
    [InlineData("js/vendors~main.js")]
    [InlineData("it's [final], v1.2+3 & more!.txt")]
    [InlineData("secret-door.png")]
    [InlineData("credits.json")]
    [InlineData("forest.map")]
    public void Accepts_letters_of_every_language_and_ordinary_punctuation(string path) =>
        Assert.Null(PackagePath.Refusal(path));

    [Theory]
    [InlineData("../up.js")]
    [InlineData("/top.js")]
    [InlineData("a//b.js")]
    [InlineData("a\\b.js")]
    [InlineData("c:/b.js")]
    [InlineData(".hidden/a.js")]
    [InlineData("a/.hidden")]
    [InlineData("a./b.js")]
    [InlineData(" a.js")]
    [InlineData("a.js ")]
    [InlineData("50%.png")]
    [InlineData("c#.html")]
    [InlineData("what?.html")]
    [InlineData("a*b.js")]
    [InlineData("<img>.js")]
    [InlineData("a\"b.js")]
    [InlineData("a|b.js")]
    [InlineData("a\nb.js")]
    [InlineData("a\u007fb.js")]
    [InlineData("a\u00a0b.js")]
    [InlineData("a\u200bb.js")]
    [InlineData("gnp.\u202ejs")]
    [InlineData("a\u2028b.js")]
    [InlineData("a\ue000b.js")]
    public void Refuses_what_addresses_and_file_systems_read_differently_and_what_nobody_sees(string path) =>
        Assert.Equal(PackageRejections.UnsafePath, PackagePath.Refusal(path));

    [Fact]
    public void Refuses_half_a_character() =>
        Assert.Equal(PackageRejections.UnsafePath, PackagePath.Refusal("a" + '\ud83c' + ".js"));

    [Theory]
    [InlineData("js/index.js.map")]
    [InlineData("server.pem")]
    [InlineData(".env")]
    [InlineData(".env.production")]
    [InlineData(".git/config")]
    [InlineData("node_modules/a/index.js")]
    [InlineData("config/credentials.json")]
    [InlineData("prod.env")]
    public void Refuses_private_files_with_a_reason_of_their_own(string path) =>
        Assert.Equal(PackageRejections.PrivateFile, PackagePath.Refusal(path));

    [Fact]
    public void A_path_is_shown_on_one_short_line_without_anything_hidden()
    {
        Assert.Equal("été 1.png", PackagePath.Shown("été 1.png"));
        Assert.Equal("gnp.\ufffdjs\ufffd", PackagePath.Shown("gnp.\u202ejs\n"));
        var deep = PackagePath.Shown(string.Concat(Enumerable.Repeat("🌊/", 300)) + "end.png");
        Assert.Equal(PackagePath.MaxShown, deep.Length);
        Assert.StartsWith("…", deep);
        Assert.EndsWith("/end.png", deep);
        Assert.Equal(deep, PackagePath.Shown(deep));
    }
}
