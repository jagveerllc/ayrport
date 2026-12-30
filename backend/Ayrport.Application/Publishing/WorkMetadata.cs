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

    public static bool IsKind(string kind) => kind is Game or Story || IsNative(kind);

    /// <summary>Where the app shows a title of this kind: <c>/games/{id}</c>, <c>/stories/{id}</c> and so on.</summary>
    public static string PagePath(string kind) => kind switch
    {
        Story => "stories",
        Poem => "poetry",
        Image => "graphics",
        Track => "music",
        _ => "games"
    };

    public static bool Valid(string kind, WorkMetadata? work) => kind switch
    {
        Game => work is null,
        Story or Poem or Image or Track => work?.IsValid(kind) == true,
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
/// Who made a story, poem, graphic or track, and how. A game has none. It belongs to the title, so changing it needs no new
/// version. Like the title's other details, it has a current value and the one that is live.
/// </summary>
public sealed partial record WorkMetadata
{
    public const string Invalid = "Check the byline, the language and the other details of the work.";

    public string Author { get; init; } = "";
    public string Language { get; init; } = "";
    public string Credits { get; init; } = "";
    public string License { get; init; } = "";

    /// <summary>How it was made.</summary>
    public string Process { get; init; } = "";
    public string[] Accessibility { get; init; } = [];

    /// <summary>How long a story takes to read. 0 for the other kinds.</summary>
    public int Minutes { get; init; }

    /// <summary>A story that is read aloud.</summary>
    public bool Narrated { get; init; }

    [GeneratedRegex(@"\A[a-zA-Z]{2,8}(?:-[a-zA-Z0-9]{1,8})*\z")]
    private static partial Regex LanguageTag();

    public static bool KnownLanguage(string? language) =>
        language is { Length: <= 35 } && LanguageTag().IsMatch(language);

    /// <summary>What a new title of this kind starts with.</summary>
    public static WorkMetadata? Of(string kind, string author) => kind == PublicationKinds.Game ? null
        : new WorkMetadata { Author = author, Language = "en", Minutes = kind == PublicationKinds.Story ? 5 : 0 };

    public bool IsValid(string kind) =>
        KnownLanguage(Language) && (kind == PublicationKinds.Story ? Minutes is >= 1 and <= 1440 : Minutes == 0 && !Narrated) &&
        PlainText.Fits(Author, 160, required: true) && PlainText.Fits(Credits, 2000) && PlainText.Fits(License, 250) &&
        PlainText.Fits(Process, 4000) && Accessibility is { Length: <= 12 } &&
        Accessibility.All(s => PlainText.Fits(s, 60, required: true)) &&
        Accessibility.Distinct(StringComparer.OrdinalIgnoreCase).Count() == Accessibility.Length;

    public bool Matches(WorkMetadata? other) =>
        other is not null && (other with { Accessibility = Accessibility }) == this &&
        Accessibility.SequenceEqual(other.Accessibility);
}
