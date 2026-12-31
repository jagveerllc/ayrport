namespace Ayrport.Application.Publishing;

public sealed partial record ArtifactProfile
{
    /// <summary>
    /// The one type of work that the release says it is, by its categories and its action: a <see cref="PublicationKinds"/>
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
                "game" or "games" => PublicationKinds.Game,
                "story" or "stories" or "book" or "fiction" => PublicationKinds.Story,
                "poem" or "poetry" => PublicationKinds.Poem,
                "music" or "track" or "audio" or "song" => PublicationKinds.Track,
                "graphic" or "graphics" or "gallery" or "image" or "illustration" => PublicationKinds.Image,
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
            "play" when selected == PublicationKinds.Game => selected,
            "read" when selected is PublicationKinds.Poem or PublicationKinds.Story => selected,
            "listen" when selected == PublicationKinds.Track => selected,
            "view" when selected == PublicationKinds.Image => selected,
            _ => null
        };
    }

    /// <summary>
    /// Whether the release is a game or a story. Only these can have mature themes, and only for these are the time on the
    /// screen and script errors recorded.
    /// </summary>
    public static bool IsGameOrStory(string? json) =>
        Read(json)?.ProposedType() is PublicationKinds.Game or PublicationKinds.Story;
}

public static class MatureThemes
{
    /// <summary>Whether what players get of the title now may have mature themes (<see cref="ArtifactProfile.IsGameOrStory"/>).</summary>
    public static async Task<bool> MayBeMatureAsync(this IGameReleaseStore releases, IEditableGame game, CancellationToken ct) =>
        game.ActiveReleaseId is { } active && ArtifactProfile.IsGameOrStory(
            (await releases.FindReleaseAsync(game.Id, active, validatedOnly: true, edit: false, ct))?.ArtifactJson);
}
