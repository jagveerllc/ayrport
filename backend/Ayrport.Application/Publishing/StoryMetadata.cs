using System.Text.RegularExpressions;
using Ayrport.Application.Common;

namespace Ayrport.Application.Publishing;

public static class PublicationKinds
{
    public const string Game = "game";
    public const string Story = "story";

    public const string Poem = "poem";
    public const string Image = "image";
    public const string Track = "track";

    public static bool IsNative(string kind) => kind is Poem or Image or Track;

    /// <summary>Where the app shows a title of this kind: <c>/games/{id}</c>, <c>/stories/{id}</c> and so on.</summary>
    public static string PagePath(string kind) => kind switch
    {
        Story => "stories",
        Poem => "poetry",
        Image => "graphics",
        Track => "music",
        _ => "games"
    };

    public static bool Valid(string kind, StoryMetadata? story) => kind switch
    {
        Game or Poem or Image or Track => story is null,
        Story => story?.IsValid() == true,
        _ => false
    };
}

/// <summary>Each surface may be rolled out or withdrawn independently. No implicit production opt-in.</summary>
public sealed class StoryOptions
{
    public bool Reading { get; init; }
    public bool Uploads { get; init; }
    public bool Discovery { get; init; }
    public bool Excerpts { get; init; }
    public bool DisableWarmup { get; init; }
}

/// <summary>
/// Story-specific fields of a publication. Keep the discriminator on the parent. Each publication
/// has separate current and live versions of this value, like its synopsis and other listing fields.
/// </summary>
public sealed partial record StoryMetadata
{
    public string Author { get; init; } = "";
    public string Language { get; init; } = "";
    public int Minutes { get; init; }
    public string Credits { get; init; } = "";
    public bool Narrated { get; init; }
    public string[] Accessibility { get; init; } = [];

    [GeneratedRegex(@"\A[a-zA-Z]{2,8}(?:-[a-zA-Z0-9]{1,8})*\z")]
    private static partial Regex LanguageTag();

    public static bool KnownLanguage(string? language) =>
        language is { Length: <= 35 } && LanguageTag().IsMatch(language);

    public bool IsValid() =>
        KnownLanguage(Language) && Minutes is >= 1 and <= 1440 &&
        PlainText.Fits(Author, 160, required: true) && PlainText.Fits(Credits, 2000) &&
        Accessibility is { Length: <= 12 } && Accessibility.All(s => PlainText.Fits(s, 60, required: true)) && Accessibility.Distinct(StringComparer.OrdinalIgnoreCase).Count() == Accessibility.Length;

    public bool Matches(StoryMetadata? other) =>
        other is not null && (other with { Accessibility = Accessibility }) == this &&
        Accessibility.SequenceEqual(other.Accessibility);
}
