using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Format;

namespace Ayrport.Tests.Format;

/// <summary>
/// The format's own test collection (test/fixtures/ayr-format): the reader gives an expected answer for every file, name
/// and contents list, as every compatible reader does.
/// </summary>
public sealed class AyrCollectionTests
{
    private static readonly string Collection = Path.Combine(Repository.Root, "test", "fixtures", "ayr-format");

    [Fact]
    public async Task Every_file_gets_an_expected_answer()
    {
        // The collection written with all its cases, also the largest: node tests/make.mjs --all <folder> in its repository.
        var folder = Environment.GetEnvironmentVariable("AYRPORT_TEST_AYR_COLLECTION") is { Length: > 0 } all ? all : Collection;
        await CheckAsync(Tests(folder, "files.json").Where(test => File.Exists(FileOf(folder, test))
            || test["large"]?.GetValue<bool>() != true), test => File.OpenRead(FileOf(folder, test)));
    }

    [Fact]
    public async Task Every_name_gets_an_expected_answer() =>
        await CheckAsync(Tests(Collection, "names.json"), test => AyrBuilder.Work(
            test["names"]!.AsArray().Select(name => (name!.GetValue<string>(), "A file."u8.ToArray()))));

    [Fact]
    public async Task Every_contents_list_gets_an_expected_answer()
    {
        var parent = JsonNode.Parse(File.ReadAllBytes(Path.Combine(Collection, "lists.json")))!["base"]!;
        // Opening looks at the sizes only, so what is in the files doesn't matter here.
        var files = parent["files"]!.AsArray()
            .Select(file => (file!["path"]!.GetValue<string>(), new byte[file["size"]!.GetValue<int>()])).ToArray();
        await CheckAsync(Tests(Collection, "lists.json"), test =>
        {
            var list = parent.DeepClone().AsObject();
            foreach (var (name, value) in test["with"]?.AsObject() ?? [])
                list[name] = value?.DeepClone();
            foreach (var name in test["without"]?.AsArray() ?? [])
                list.Remove(name!.GetValue<string>());
            return AyrBuilder.Build(list, files);
        }, compare: false);
    }

    private static async Task CheckAsync(IEnumerable<JsonNode> tests, Func<JsonNode, Stream> open, bool compare = true)
    {
        var count = 0;
        var wrong = new List<string>();
        foreach (var test in tests)
        {
            count++;
            await using var file = open(test);
            var (answer, why) = await AnswerAsync(file, compare);
            if (!Expected(test).Contains(answer))
                wrong.Add($"{test["id"]} ({test["about"]}): {answer} {why}");
        }
        Assert.Empty(wrong);
        Assert.NotEqual(0, count);
    }

    private static async Task<(string Answer, string Why)> AnswerAsync(Stream file, bool compare)
    {
        try
        {
            var opened = await AyrFile.OpenAsync(file);
            if (compare)
                await opened.CompareAllAsync();
            return ("open", "");
        }
        catch (AyrException error)
        {
            return (JsonNamingPolicy.CamelCase.ConvertName(error.Answer.ToString()), $"{error.Rule} {error.Message}");
        }
    }

    /// <summary>names.json says only whether a name is right. A later Unicode may allow more of them.</summary>
    private static string[] Expected(JsonNode test) =>
        test["answer"]?.AsArray().Select(answer => answer!.GetValue<string>()).ToArray() ??
        (test["valid"]!.GetValue<bool>() ? ["open"] : test["later"] is null ? ["refuse"] : ["refuse", "open"]);

    private static IEnumerable<JsonNode> Tests(string folder, string list) =>
        JsonNode.Parse(File.ReadAllBytes(Path.Combine(folder, list)))!["tests"]!.AsArray().Select(test => test!);

    private static string FileOf(string folder, JsonNode test) => Path.Combine(folder, test["file"]!.GetValue<string>());
}
