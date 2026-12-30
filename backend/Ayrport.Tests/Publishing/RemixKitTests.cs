using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Remixes;
using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Tests.Publishing;

public sealed class RemixKitTests
{
    [Theory]
    [InlineData("lantern")]
    [InlineData("ember")]
    public void Only_the_exact_editor_build_can_represent_a_remix(string kit)
    {
        string Read(string suffix) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, kit + suffix + ".json"));
        var content = Read("-starter");
        var project = new ProjectSourceRecord
        {
            Content = content, Compiler = kit + "-v1/free",
            InputSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)))
        };
        // The real production compiler checks its output against this same fixture in test/creation/kits/build.mjs.
        var files = JsonSerializer.Deserialize<Dictionary<string, string>>(Read("-files"))!
            .Select(pair => new ProcessedFile(pair.Key, 1, pair.Value)).ToArray();
        Assert.True(FreeKitOutput.Matches(project, files.Reverse()));
        Assert.False(FreeKitOutput.Matches(project, files.Skip(1)));
        Assert.False(FreeKitOutput.Matches(project, files.Append(files[0])));
        Assert.False(FreeKitOutput.Matches(project, files.Append(new ProcessedFile("extra.js", 1, new string('a', 64)))));
        foreach (var file in files)
            Assert.False(FreeKitOutput.Matches(project, files.Select(f => f == file ? f with { Sha256 = "" } : f)));
    }
}
