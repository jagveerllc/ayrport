using Jagveer.Platform.Contracts.Formats;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ayrport.Application.Common;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Application.Publishing;

/// <summary>One value of a <see cref="LabelType"/>, such as "Illustrated".</summary>
public sealed record LabelValue
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";

    /// <summary>The name in other languages, by language (<c>de</c>); null for none.</summary>
    public Dictionary<string, string>? Names { get; init; }

    /// <summary>Other words that a search finds it by.</summary>
    [JsonIgnore]
    public string[] Aliases { get; init; } = [];
}

/// <summary>
/// One way this instance sorts a kind of title, such as a story's style. A title has one of its values, or with
/// <see cref="Boolean"/> either <c>true</c> or <c>false</c>.
/// </summary>
public sealed record LabelType
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public Dictionary<string, string>? Names { get; init; }
    public bool Boolean { get; init; }
    public LabelValue[] Values { get; init; } = [];

    /// <summary>Every label of this type, in the operator's order.</summary>
    internal IEnumerable<string> Labels() =>
        (Boolean ? ["true", "false"] : Values.Select(value => value.Key)).Select(value => $"{Key}:{value}");
}

/// <summary>The titles with one of <paramref name="Labels"/>, or with <paramref name="Without"/> those with none of them.</summary>
public sealed record LabelFilter(string[] Labels, bool Without = false);

/// <summary>
/// The labels this instance's operator offers for each kind of title (<c>Catalog:Labels</c>). Publishers pick from them
/// and people browse by them. A label is written <c>type:value</c>, such as <c>style:illustrated</c>, in an address, the
/// database and this code. JSON has a title's labels as an object (<see cref="LabelsJson"/>).
/// </summary>
public sealed partial class CatalogLabels
{
    /// <summary>The languages of the web app, which shows a name in one of them.</summary>
    private static readonly string[] Languages = ["en", "de", "es", "fr"];

    public const int MaxTypes = 10;
    public const int MaxValues = 100;

    private const int MaxKey = 40;
    private const int MaxName = 60;

    private readonly IReadOnlyDictionary<string, LabelType[]> types;

    /// <exception cref="InvalidOperationException">A type or value that can't work, by its setting.</exception>
    public CatalogLabels(IReadOnlyDictionary<string, LabelType[]>? types = null)
    {
        this.types = types ?? new Dictionary<string, LabelType[]>();
        foreach (var (kind, offered) in this.types)
        {
            var at = $"Catalog:Labels:{kind}";
            Require(CatalogOptions.Known(kind), at, "isn't a kind of title: use game, story, poem, image or track.");
            Require(offered.Length <= MaxTypes, at, $"has more than {MaxTypes} types.");
            Distinct(offered.Select(type => type.Key), at);
            foreach (var type in offered)
            {
                Named(type.Key, type.Name, type.Names, at);
                var values = $"{at}:{type.Key}";
                Require(type.Boolean == (type.Values.Length == 0), values,
                    "needs Values, or Boolean and no Values.");
                Require(type.Values.Length <= MaxValues, values, $"has more than {MaxValues} values.");
                Distinct(type.Values.Select(value => value.Key), values);
                foreach (var value in type.Values)
                {
                    Named(value.Key, value.Name, value.Names, values);
                    Require(value.Key is not ("true" or "false"), values, "needs Boolean for true and false.");
                    Require(value.Aliases.All(alias => ShownText.Clean(alias, MaxName) == alias), values,
                        $"needs Aliases of up to {MaxName} characters.");
                }
            }
        }
    }

    /// <summary>The types offered for a kind, in the operator's order. The first one leads the catalog.</summary>
    public IReadOnlyList<LabelType> Of(string kind) => types.GetValueOrDefault(kind) ?? [];

    /// <summary>
    /// The labels offered now, in the operator's order. One the operator has dropped stays with a title until its publisher
    /// saves its details again, and is shown nowhere.
    /// </summary>
    public string[] Keep(string kind, IEnumerable<string> labels)
    {
        var chosen = labels.ToHashSet(StringComparer.Ordinal);
        return [.. Of(kind).SelectMany(type => type.Labels()).Where(chosen.Contains)];
    }

    /// <summary>Why these can't be a title's labels, in words that say what can; null when they can.</summary>
    public string? Problem(string kind, IReadOnlyCollection<string> labels) => Unknown(kind, labels) ??
        Of(kind).Where(type => type.Labels().Count(labels.Contains) > 1).Select(type => $"Choose one {type.Key} label.")
            .FirstOrDefault();

    /// <summary><see cref="Keep"/> for labels a publisher sends, which are refused when they can't be this kind of title's.</summary>
    public string[] Accept(string kind, IReadOnlyCollection<string> labels) => Problem(kind, labels) is { } problem
        ? throw new ProblemException("invalid-labels", 400, "Labels not accepted", problem) : Keep(kind, labels);

    /// <summary>The first of them that isn't offered, in words that say which are; null when all are.</summary>
    public string? Unknown(string kind, IEnumerable<string> labels)
    {
        foreach (var label in labels)
        {
            var type = Of(kind).FirstOrDefault(type => label?.StartsWith(type.Key + ":", StringComparison.Ordinal) == true);
            if (type?.Labels().Contains(label) == true) continue;
            var offered = (type?.Labels() ?? Of(kind).Select(t => t.Key + ":…")).ToArray();
            return offered.Length == 0 ? $"This instance has no {kind} labels."
                : $"“{label?[..Math.Min(label.Length, 80)]}” isn't a {kind} label here. Use {string.Join(", ", offered)}.";
        }
        return null;
    }

    /// <summary>
    /// What a list with these labels shows: one of the labels of each type named. A title that says nothing about a
    /// <see cref="LabelType.Boolean"/> type counts as false.
    /// </summary>
    public IReadOnlyList<LabelFilter> Filter(string kind, IReadOnlyCollection<string> labels)
    {
        var filters = new List<LabelFilter>();
        foreach (var type in Of(kind))
        {
            var chosen = type.Labels().Where(labels.Contains).ToArray();
            if (type.Boolean && chosen.Length == 1)
                filters.Add(new([$"{type.Key}:true"], Without: chosen[0] != $"{type.Key}:true"));
            else if (!type.Boolean && chosen.Length > 0)
                filters.Add(new(chosen));
        }
        return filters;
    }

    /// <summary>What a title's labels have in common with others like it: its values of the first type that has some.</summary>
    public LabelFilter? Similar(string kind, IReadOnlyCollection<string> labels) => Of(kind).Where(type => !type.Boolean)
        .Select(type => type.Labels().Where(labels.Contains).ToArray())
        .Where(shared => shared.Length > 0).Select(shared => new LabelFilter(shared)).FirstOrDefault();

    /// <summary>
    /// The labels that people mean by <paramref name="word"/>: it is part of a value's name or alias, or of the name of a
    /// yes or no type. With <paramref name="close"/>, one wrong letter is a typing mistake.
    /// </summary>
    public string[] Named(string kind, string word, bool close = false) =>
        [.. Of(kind).SelectMany(type => type.Boolean
            ? type.Labels().Take(Means(word, close, InEveryLanguage(type.Name, type.Names)) ? 1 : 0)
            : type.Values.Where(value => Means(word, close, [.. InEveryLanguage(value.Name, value.Names), .. value.Aliases]))
                .Select(value => $"{type.Key}:{value.Key}"))];

    private static IEnumerable<string> InEveryLanguage(string name, Dictionary<string, string>? names) =>
        names is null ? [name] : [name, .. names.Values];

    private static bool Means(string word, bool close, IEnumerable<string> names) => names.Any(name =>
        name.Contains(word, StringComparison.OrdinalIgnoreCase) || close && word.Length >= 5 &&
        name.Split(' ').Any(part => OneLetterOff(part.ToUpperInvariant(), word.ToUpperInvariant())));

    // One letter changed, missing, too many, or swapped with its neighbour.
    private static bool OneLetterOff(string name, string word)
    {
        if (Math.Abs(name.Length - word.Length) > 1) return false;
        var same = name.Zip(word).TakeWhile(pair => pair.First == pair.Second).Count();
        var (left, right) = (name[same..], word[same..]);
        return left.Length == right.Length
            ? left.Length == 0 || left[1..] == right[1..] ||
              left.Length > 1 && (left[0], left[1]) == (right[1], right[0]) && left[2..] == right[2..]
            : left.Length > right.Length ? left[1..] == right : left == right[1..];
    }

    private static void Named(string key, string name, Dictionary<string, string>? names, string at)
    {
        Require(key.Length <= MaxKey && Slug().IsMatch(key), at,
            $"needs a Key of up to {MaxKey} lowercase letters, digits and single hyphens on every entry.");
        Require(ShownText.Clean(name, MaxName) == name, $"{at}:{key}", $"needs a Name of up to {MaxName} characters.");
        Require(names?.All(n => Languages.Contains(n.Key) && ShownText.Clean(n.Value, MaxName) == n.Value) != false,
            $"{at}:{key}", $"needs Names of up to {MaxName} characters, each under one of {string.Join(", ", Languages)}.");
    }

    private static void Distinct(IEnumerable<string> keys, string at) =>
        Require(keys.GroupBy(key => key).All(group => group.Count() == 1), at, "has the same Key twice.");

    private static void Require(bool valid, string at, string problem)
    {
        if (!valid) throw new InvalidOperationException($"{at} {problem}");
    }

    [GeneratedRegex(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z")]
    private static partial Regex Slug();
}
