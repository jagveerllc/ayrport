namespace Ayrport.Application.Publishing;

/// <summary>The types that a title for sale can have. Accounts has the same ones.</summary>
public static class CommercialTypes
{
    public const string Game = "game";
    public const string Story = "story";
    public const string Poem = "poem";
    public const string Image = "image";
    public const string Track = "track";
}

public sealed partial record ArtifactProfile
{
    /// <summary>
    /// The one type of work that the release says it is, by its categories and its action: a <see cref="CommercialTypes"/>
    /// value, or null when it names none, several or one that has no type here. Before a sale, a reviewer in Accounts
    /// approves it for the exact version.
    /// </summary>
    public string? ProposedType()
    {
        string? selected = null;
        foreach (var category in Categories)
        {
            var candidate = category switch
            {
                "game" or "games" => CommercialTypes.Game,
                "story" or "stories" or "book" or "fiction" => CommercialTypes.Story,
                "poem" or "poetry" => CommercialTypes.Poem,
                "music" or "track" or "audio" or "song" => CommercialTypes.Track,
                "graphic" or "graphics" or "gallery" or "image" or "illustration" => CommercialTypes.Image,
                "video" or "film" or "movie" or "animation" => "unsupported",
                _ => null
            };
            if (candidate is null) continue;
            if (candidate == "unsupported" || selected != null && selected != candidate) return null;
            selected = candidate;
        }
        return Action switch
        {
            "explore" => selected,
            "play" when selected == CommercialTypes.Game => selected,
            "read" when selected is CommercialTypes.Poem or CommercialTypes.Story => selected,
            "listen" when selected == CommercialTypes.Track => selected,
            "view" when selected == CommercialTypes.Image => selected,
            _ => null
        };
    }
}
