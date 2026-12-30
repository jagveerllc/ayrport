namespace Ayrport.Application.Publishing;

/// <summary>
/// A fixed list of keys a publisher picks from, in the order the app lists them, and the most one title can have.
/// </summary>
public sealed class KeyList(int most, params string[] keys)
{
    public int Most => most;

    public IReadOnlyList<string> All => keys;

    public bool Has(string? key) => key is not null && keys.Contains(key, StringComparer.Ordinal);

    /// <summary>Valid when every key is on the list, with at most <see cref="Most"/> distinct ones.</summary>
    public bool IsValid(IReadOnlyList<string>? chosen) =>
        chosen is null || chosen.All(Has) && chosen.Distinct(StringComparer.Ordinal).Count() <= most;

    /// <summary>Distinct keys in the list's order: what is stored, so equal choices compare equal.</summary>
    public string[] Normalize(IEnumerable<string> chosen)
    {
        var set = chosen.ToHashSet(StringComparer.Ordinal);
        return keys.Where(set.Contains).ToArray();
    }
}

/// <summary>
/// What a publisher says about how a game is played. How it is sorted is up to the operator (<see cref="CatalogLabels"/>).
/// </summary>
public static class GameFacts
{
    public static readonly KeyList InputDevices = new(4, "keyboard", "mouse", "touch", "gamepad");
}

/// <summary>
/// A title's tags: words of the publisher's own that people may search for, such as another name for the kind of game.
/// Players see them on its page.
/// </summary>
public static class GameTags
{
    public const int Most = 10;
    public const int MaxLength = 30;

    public static readonly string Invalid = $"Use up to {Most} tags of up to {MaxLength} characters each.";

    public static bool IsValid(IReadOnlyList<string>? tags) => tags is null || Normalize(tags) is { Length: <= Most } kept &&
        kept.All(tag => tag.Length is > 0 and <= MaxLength && !tag.Any(char.IsControl));

    /// <summary>Trimmed, without repeats in any case, in the publisher's order.</summary>
    public static string[] Normalize(IEnumerable<string> tags) =>
        tags.Select(tag => tag?.Trim() ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}

/// <summary>
/// How the play page frames a game: its aspect ratio, or the whole player. It
/// changes nothing players read, so it applies at once and never starts a new metadata revision.
/// </summary>
public static class GameDisplayModes
{
    /// <summary>16:9, the default.</summary>
    public const string Wide = "wide";

    /// <summary>Every mode's key: 16:9, 4:3, 9:16 (portrait) and the whole player.</summary>
    public static readonly IReadOnlyList<string> All = [Wide, "standard", "portrait", "fill"];

    public static bool IsMode(string? key) => key is not null && All.Contains(key, StringComparer.Ordinal);
}

/// <summary>The limits on the text a game's page shows besides its title and description.</summary>
public static class GameDetailsText
{
    /// <summary>The controls and how to play, plain text.</summary>
    public const int MaxControls = 1000;
}
