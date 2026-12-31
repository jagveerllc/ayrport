using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Application.Publishing;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Application;

/// <summary>The labels an operator offers, and what a publisher and a catalog can do with them.</summary>
public sealed class CatalogLabelsTests
{
    private static readonly CatalogLabels Labels = ExampleLabels.Catalog.Labels;

    [Fact]
    public void The_example_configures_one_shared_catalog()
    {
        Assert.Equal((3, true), (Labels.Types.Count, Labels.Types[2].Boolean));
        Assert.Empty(new CatalogOptions().Labels.Types);
    }

    [Fact]
    public void A_title_has_one_label_of_a_type_and_only_those_offered()
    {
        Assert.Null(Labels.Problem([]));
        Assert.Null(Labels.Problem(["genre:adventure", "multiplayer:false"]));
        Assert.Equal("Choose one style label.", Labels.Problem(["style:2d", "style:3d"]));
        Assert.Equal("Choose one multiplayer label.",
            Labels.Problem(["multiplayer:true", "multiplayer:false"]));
        Assert.Equal("“multiplayer:maybe” isn't a label here. Use multiplayer:true, multiplayer:false.",
            Labels.Problem(["multiplayer:maybe"]));
        Assert.Equal("“Style:2d” isn't a label here. Use genre:…, style:…, multiplayer:….",
            Labels.Problem(["Style:2d"]));
        Assert.Equal("“” isn't a label here. Use genre:…, style:…, multiplayer:….",
            Labels.Problem([null!]));
        Assert.Equal("This instance has no labels.", new CatalogLabels().Problem(["genre:adventure"]));
    }

    [Fact]
    public void In_json_a_type_has_its_value_and_a_yes_or_no_is_one()
    {
        var card = new Titled(["style:2d", "multiplayer:false"]);
        const string json = """{"Labels":{"style":"2d","multiplayer":false}}""";
        Assert.Equal(json, JsonSerializer.Serialize(card));
        Assert.Equal(card.Labels, JsonSerializer.Deserialize<Titled>(json)!.Labels);
        Assert.Null(JsonSerializer.Deserialize<Titled>("{}")!.Labels);
        // Anything else is a label nobody offers, so the publisher reads what is.
        Assert.Equal(["style:3", "genre:[\"arcade\"]"],
            JsonSerializer.Deserialize<Titled>("""{"Labels":{"style":3,"genre":["arcade"]}}""")!.Labels);
    }

    private sealed record Titled([property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string>? Labels);

    [Fact]
    public void A_label_the_operator_dropped_is_not_shown()
    {
        Assert.Equal(["genre:adventure", "style:2d"],
            Labels.Keep(["style:2d", "style:claymation", "genre:adventure", "mood:calm"]));
    }

    [Theory]
    [InlineData("genre:puzzle multiplayer:true", "genre:puzzle")]
    [InlineData("multiplayer:true style:3d", "style:3d")]
    [InlineData("multiplayer:true", null)]
    public void Alike_is_what_shares_a_value_of_the_first_type_that_has_some(string labels, string? shared) =>
        Assert.Equal(shared, Labels.Similar(labels.Split(' ')) is { } filter ? string.Join(' ', filter.Labels) : null);

    [Theory]
    [InlineData("rpg", false, "genre:role-playing")]
    [InlineData("puzz", false, "genre:puzzle")]
    [InlineData("multiplayer", false, "multiplayer:true")]
    [InlineData("pzzule", false, "")]
    [InlineData("puzlze", true, "genre:puzzle")]
    [InlineData("puzle", true, "genre:puzzle")]
    [InlineData("puzzzle", true, "genre:puzzle")]
    [InlineData("puzxle", true, "genre:puzzle")]
    [InlineData("puxxle", true, "")]
    [InlineData("wrod", true, "")]
    public void A_word_means_the_labels_with_a_name_like_it(string word, bool close, string labels) =>
        Assert.Equal(labels, string.Join(' ', Labels.Named(word, close)));

    [Fact]
    public void A_value_is_found_by_its_name_in_every_language()
    {
        var labels = new CatalogLabels(
            [Type("mood") with { Values = [new() { Key = "calm", Name = "Calm", Names = new() { ["de"] = "Ruhig" } }] }]);
        Assert.Equal(["mood:calm"], labels.Named("ruhig"));
    }

    public static TheoryData<LabelType[], string> Refused => new()
    {
        { [Type("genre"), Type("genre")], "Catalog:Labels has the same Key twice." },
        { [Type("Genre")], "Catalog:Labels needs a Key" },
        { [Type("genre") with { Name = " " }], "Catalog:Labels:genre needs a Name" },
        { [Type("genre") with { Names = new() { ["de/"] = "Genre" } }], "Catalog:Labels:genre needs Names" },
        { [Type("genre") with { Names = new() { ["de-AT"] = "Genre" } }], "Catalog:Labels:genre needs Names" },
        { [Type("genre") with { Values = [] }], "Catalog:Labels:genre needs Values, or Boolean" },
        { [Type("genre") with { Boolean = true }], "Catalog:Labels:genre needs Values, or Boolean" },
        { [Type("genre") with { Values = [Value("true")] }], "Catalog:Labels:genre needs Boolean for true" },
        { [Type("genre") with { Values = [Value("a"), Value("a")] }], "Catalog:Labels:genre has the same Key twice." },
        { [Type("genre") with { Values = [Value("a") with { Aliases = [""] }] }], "Catalog:Labels:genre needs Aliases" },
        { [Type("genre") with { Values = [Value("a:b")] }], "Catalog:Labels:genre needs a Key" },
        { [.. Enumerable.Range(0, 11).Select(i => Type($"t{i}"))], "Catalog:Labels has more than 10 types." }
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_mistake_in_the_settings_says_where_it_is(LabelType[] types, string message)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            new CatalogLabels(types));
        Assert.StartsWith(message, error.Message);
    }

    private static LabelType Type(string key) => new() { Key = key, Name = "A type", Values = [Value("one"), Value("two")] };

    private static LabelValue Value(string key) => new() { Key = key, Name = "A value" };
}
