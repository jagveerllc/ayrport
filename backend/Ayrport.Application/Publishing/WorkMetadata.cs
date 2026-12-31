using System.Text.RegularExpressions;

namespace Ayrport.Application.Publishing;

public static class PublicationKinds
{
    public const string Game = "game";
    public const string Story = "story";

    public const string Poem = "poem";
    public const string Image = "image";
    public const string Track = "track";

    // Commercial categories still use these names. Only the game storage discriminator
    // can own a web artifact. Its category belongs to the validated release profile.
    public static bool Valid(string kind, WorkMetadata? work) => kind == Game && work is null;
}

/// <summary>Stored metadata for historical database rows. New artifacts use the release profile.</summary>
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

    public bool Matches(WorkMetadata? other) =>
        other is not null && (other with { Accessibility = Accessibility }) == this &&
        Accessibility.SequenceEqual(other.Accessibility);
}
