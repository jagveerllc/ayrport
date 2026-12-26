using System.Text.RegularExpressions;

namespace Ayrport.Tests.Api;

/// <summary>
/// Every stable code the server answers is documented (docs/workspaces.md "Problems", or the page of its area:
/// media.md, publishing.md, contracts.md, game-services.md), so clients can branch on it.
/// </summary>
public sealed partial class ProblemCodesDocumentedTests
{
    [Fact]
    public void Every_problem_code_the_server_answers_is_in_the_docs()
    {
        var root = Repository.Root;
        var source = string.Concat(new[] { "Ayrport.Api", "Ayrport.Application", "Ayrport.Infrastructure" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, "backend", project), "*.cs",
                SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}") &&
                !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(File.ReadAllText));
        var codes = Code().Matches(source).Select(match => match.Groups["code"].Value).ToHashSet();
        var docs = string.Concat(Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md").Select(File.ReadAllText));

        Assert.True(codes.Count > 60, $"Found only {codes.Count} codes: has the way problems are written changed?");
        Assert.Empty(codes.Where(code => !docs.Contains($"`{code}`", StringComparison.Ordinal)).Order());
    }

    /// <summary>A status and a code: <c>Problem(409, "code"</c>, <c>WithProblem(400, "code"</c>, <c>(404, "code", "</c>.</summary>
    [GeneratedRegex("""(?:Problem\(\s*(?:StatusCodes\.\w+|\d{3})\s*,\s*|\(\s*\d{3}\s*,\s*)"(?<code>[a-z][a-z0-9-]+)"\s*,""")]
    private static partial Regex Code();
}
