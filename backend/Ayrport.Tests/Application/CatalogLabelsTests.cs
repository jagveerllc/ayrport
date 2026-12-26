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
    public void The_example_covers_every_kind()
    {
        foreach (var kind in new[] { "game", "story", "poem", "image", "track" })
            Assert.Equal((3, true), (Labels.Of(kind).Count, Labels.Of(kind)[2].Boolean));
        Assert.Empty(new CatalogOptions().Labels.Of("game"));
    }

    [Fact]
    public void A_title_has_one_label_of_a_type_and_only_those_offered()
    {
        Assert.Null(Labels.Problem("story", []));
        Assert.Null(Labels.Problem("story", ["story-type:documentaries", "audience-participation:false"]));
        Assert.Equal("Choose one style label.", Labels.Problem("story", ["style:animated", "style:illustrated"]));
        Assert.Equal("Choose one audience-participation label.",
            Labels.Problem("story", ["audience-participation:true", "audience-participation:false"]));
        Assert.Equal("“audience-participation:maybe” isn't a story label here. Use audience-participation:true, audience-participation:false.",
            Labels.Problem("story", ["audience-participation:maybe"]));
        Assert.Equal("“Style:animated” isn't a story label here. Use story-type:…, style:…, audience-participation:….",
            Labels.Problem("story", ["Style:animated"]));
        Assert.Equal("“” isn't a story label here. Use story-type:…, style:…, audience-participation:….",
            Labels.Problem("story", [null!]));
        Assert.Equal("This instance has no story labels.", new CatalogLabels().Problem("story", ["story-type:documentaries"]));
    }

    [Fact]
    public void In_json_a_type_has_its_value_and_a_yes_or_no_is_one()
    {
        var card = new Titled(["style:animated", "audience-participation:false"]);
        const string json = """{"Labels":{"style":"animated","audience-participation":false}}""";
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
        Assert.Equal(["story-type:documentaries", "style:animated"],
            Labels.Keep("story", ["style:animated", "style:claymation", "story-type:documentaries", "mood:calm"]));
    }

    [Theory]
    [InlineData("genre:puzzle multiplayer:true", "genre:puzzle")]
    [InlineData("multiplayer:true style:3d", "style:3d")]
    [InlineData("multiplayer:true", null)]
    public void Alike_is_what_shares_a_value_of_the_first_type_that_has_some(string labels, string? shared) =>
        Assert.Equal(shared, Labels.Similar("game", labels.Split(' ')) is { } filter ? string.Join(' ', filter.Labels) : null);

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
        Assert.Equal(labels, string.Join(' ', Labels.Named("game", word, close)));

    [Fact]
    public void A_value_is_found_by_its_name_in_every_language()
    {
        var labels = new CatalogLabels(new Dictionary<string, LabelType[]>
        {
            ["track"] = [Type("mood") with { Values = [new() { Key = "calm", Name = "Calm", Names = new() { ["de"] = "Ruhig" } }] }]
        });
        Assert.Equal(["mood:calm"], labels.Named("track", "ruhig"));
    }

    public static TheoryData<string, LabelType[], string> Refused => new()
    {
        { "video", [Type("genre")], "Catalog:Labels:video isn't a kind of title" },
        { "game", [Type("genre"), Type("genre")], "Catalog:Labels:game has the same Key twice." },
        { "game", [Type("Genre")], "Catalog:Labels:game needs a Key" },
        { "game", [Type("genre") with { Name = " " }], "Catalog:Labels:game:genre needs a Name" },
        { "game", [Type("genre") with { Names = new() { ["de/"] = "Genre" } }], "Catalog:Labels:game:genre needs Names" },
        { "game", [Type("genre") with { Names = new() { ["de-AT"] = "Genre" } }], "Catalog:Labels:game:genre needs Names" },
        { "game", [Type("genre") with { Values = [] }], "Catalog:Labels:game:genre needs Values, or Boolean" },
        { "game", [Type("genre") with { Boolean = true }], "Catalog:Labels:game:genre needs Values, or Boolean" },
        { "game", [Type("genre") with { Values = [Value("true")] }], "Catalog:Labels:game:genre needs Boolean for true" },
        { "game", [Type("genre") with { Values = [Value("a"), Value("a")] }], "Catalog:Labels:game:genre has the same Key twice." },
        { "game", [Type("genre") with { Values = [Value("a") with { Aliases = [""] }] }], "Catalog:Labels:game:genre needs Aliases" },
        { "game", [Type("genre") with { Values = [Value("a:b")] }], "Catalog:Labels:game:genre needs a Key" },
        { "game", [.. Enumerable.Range(0, 11).Select(i => Type($"t{i}"))], "Catalog:Labels:game has more than 10 types." }
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_mistake_in_the_settings_says_where_it_is(string kind, LabelType[] types, string message)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            new CatalogLabels(new Dictionary<string, LabelType[]> { [kind] = types }));
        Assert.StartsWith(message, error.Message);
    }

    private static LabelType Type(string key) => new() { Key = key, Name = "A type", Values = [Value("one"), Value("two")] };

    private static LabelValue Value(string key) => new() { Key = key, Name = "A value" };
}
