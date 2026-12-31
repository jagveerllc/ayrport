using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ayrport.Format;

/// <summary>
/// Checks a value against <c>ayr.schema.json</c>, the form that the specification itself gives. It knows the words of
/// JSON Schema that this schema uses and refuses to start with any other, so that a newer schema can't be half checked.
/// </summary>
internal sealed partial class Schema
{
    /// <summary>The place of the first fault at or below <c>at</c>, or null.</summary>
    private delegate string? Check(JsonElement value, string at);

    private static readonly Schema File = Load();

    /// <summary>The contents list, and the list of the source part.</summary>
    public static string? FaultInContents(JsonElement list) => File._contents(list, "");
    public static string? FaultInSource(JsonElement list) => File._source(list, "");

    private readonly JsonElement _root;
    private readonly Dictionary<string, Check> _named = [];
    private readonly Check _contents;
    private readonly Check _source;

    private Schema(JsonElement root)
    {
        _root = root;
        _contents = Compile(root);
        _source = Named("#/$defs/sourceList");
    }

    private static Schema Load()
    {
        using var stream = typeof(Schema).Assembly.GetManifestResourceStream("ayr.schema.json")!;
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return new(JsonElement.Parse(bytes.ToArray()));
    }

    private Check Named(string address)
    {
        if (!_named.TryGetValue(address, out var check))
        {
            var schema = address.Split('/').Skip(1).Aggregate(_root, (at, name) => at.GetProperty(name));
            _named[address] = check = Compile(schema);
        }
        return check;
    }

    private Check Compile(JsonElement schema)
    {
        var checks = new List<Check>();
        foreach (var word in schema.EnumerateObject())
            if (Compile(word.Name, word.Value, schema) is { } check)
                // A length comes before the pattern, so that no pattern runs over a text of any length.
                checks.Insert(word.Name == "pattern" ? checks.Count : 0, check);
        return (value, at) =>
        {
            foreach (var check in checks)
                if (check(value, at) is { } fault)
                    return fault;
            return null;
        };
    }

    private Check? Compile(string word, JsonElement rule, JsonElement schema)
    {
        switch (word)
        {
            case "$schema" or "$id" or "$defs" or "title" or "description" or "then":
                return null;
            case "$ref":
                return Named(rule.GetString()!);
            case "type":
                var type = rule.GetString()!;
                return When(value => type switch
                {
                    "object" => value.ValueKind == JsonValueKind.Object,
                    "array" => value.ValueKind == JsonValueKind.Array,
                    "string" => value.ValueKind == JsonValueKind.String,
                    "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    "integer" => value.ValueKind == JsonValueKind.Number && double.IsInteger(value.GetDouble()),
                    _ => throw new NotSupportedException(type),
                });
            case "const":
                return When(value => JsonElement.DeepEquals(value, rule));
            case "enum":
                return When(value => rule.EnumerateArray().Any(choice => JsonElement.DeepEquals(value, choice)));
            case "pattern":
                var pattern = Pattern(rule.GetString()!);
                return Text(text => pattern.IsMatch(text));
            case "minLength":
                return Text(text => Length(text) >= rule.GetInt32());
            case "maxLength":
                return Text(text => Length(text) <= rule.GetInt32());
            case "minimum":
                return When(value => value.ValueKind != JsonValueKind.Number || value.GetDouble() >= rule.GetDouble());
            case "maximum":
                return When(value => value.ValueKind != JsonValueKind.Number || value.GetDouble() <= rule.GetDouble());
            case "minItems":
                return List(list => list.GetArrayLength() >= rule.GetInt32());
            case "maxItems":
                return List(list => list.GetArrayLength() <= rule.GetInt32());
            case "uniqueItems" when rule.GetBoolean():
                // Everywhere in this schema these are texts, and "items" refuses anything else.
                return List(list => list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString()).GroupBy(item => item).All(same => same.Count() == 1));
            case "items":
                var item = Compile(rule);
                return (value, at) => value.ValueKind != JsonValueKind.Array ? null : value.EnumerateArray()
                    .Select((one, index) => item(one, $"{at}/{index}")).FirstOrDefault(fault => fault is not null);
            case "required":
                return (value, at) => value.ValueKind != JsonValueKind.Object ? null : rule.EnumerateArray()
                    .Where(name => !value.TryGetProperty(name.GetString()!, out _))
                    .Select(name => $"{at}/{name.GetString()}").FirstOrDefault();
            case "maxProperties":
                return When(value => value.ValueKind != JsonValueKind.Object ||
                    value.EnumerateObject().Count() <= rule.GetInt32());
            case "properties":
                var members = rule.EnumerateObject().ToDictionary(member => member.Name, member => Compile(member.Value));
                return Members((member, at) =>
                    members.TryGetValue(member.Name, out var check) ? check(member.Value, at) : null);
            case "additionalProperties" when !schema.TryGetProperty("properties", out _):
                var other = Compile(rule);
                return Members((member, at) => other(member.Value, at));
            case "propertyNames":
                var names = Compile(rule);
                return Members((member, at) =>
                    names(JsonSerializer.SerializeToElement(member.Name), at));
            case "if":
                var condition = Compile(rule);
                var then = Compile(schema.GetProperty("then"));
                return (value, at) => condition(value, at) is null ? then(value, at) : null;
            case "anyOf":
                var choices = rule.EnumerateArray().Select(Compile).ToArray();
                return (value, at) => choices.Any(choice => choice(value, at) is null) ? null : at;
            default:
                throw new NotSupportedException($"ayr.schema.json uses {word}, which isn't checked here.");
        }
    }

    private static Check When(Func<JsonElement, bool> right) => (value, at) => right(value) ? null : at;

    private static Check Text(Func<string, bool> right) =>
        When(value => value.ValueKind != JsonValueKind.String || right(value.GetString()!));

    private static Check List(Func<JsonElement, bool> right) =>
        When(value => value.ValueKind != JsonValueKind.Array || right(value));

    private static Check Members(Func<JsonProperty, string, string?> check) =>
        (value, at) => value.ValueKind != JsonValueKind.Object ? null : value.EnumerateObject()
            .Select(member => check(member, $"{at}/{member.Name}")).FirstOrDefault(fault => fault is not null);

    /// <summary>A length counts Unicode characters, and .NET's strings count UTF-16 units.</summary>
    private static int Length(string text) => text.Length - text.Count(char.IsLowSurrogate);

    /// <summary>
    /// The patterns are JavaScript's with the flag <c>u</c>. Two things differ in .NET: <c>$</c> also matches before a last
    /// line break, and a character beyond U+FFFF is two in a class. So what such a range at the end of <c>[^…]</c>
    /// excludes is looked for in front of the class.
    /// </summary>
    private static Regex Pattern(string pattern)
    {
        if (pattern.EndsWith('$'))
            pattern = pattern[..^1] + @"\z";
        pattern = WideRange().Replace(pattern, "(?:(?!$2[$3-$4])$1])");
        if (pattern.Any(char.IsSurrogate) && !WideCondition().IsMatch(pattern))
            throw new NotSupportedException("ayr.schema.json has a pattern that isn't translated here.");
        return new(pattern, RegexOptions.CultureInvariant);
    }

    [GeneratedRegex(@"(\[\^(?:[^\]\\]|\\.)*)([\uD800-\uDBFF])([\uDC00-\uDFFF])-\2([\uDC00-\uDFFF])\]")]
    private static partial Regex WideRange();

    [GeneratedRegex(@"\(\?![\uD800-\uDBFF]\[[\uDC00-\uDFFF]-[\uDC00-\uDFFF]\]\)")]
    private static partial Regex WideCondition();
}
