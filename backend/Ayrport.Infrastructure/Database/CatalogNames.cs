using System.Text.Json;
using Ayrport.Application.Publishing;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// What people call a title, for the catalog's search: its title and author, its tags, and what kind of thing it is and
/// on which devices, in the words people type. The search reads this text, the description, the names of the title's
/// labels (as the operator set them now) and the name of its maker.
/// </summary>
internal static class CatalogNames
{
    /// <summary>How like a name a word must be to count as a typing mistake of it, from 0 to 1.</summary>
    private const double Close = 0.4;

    /// <summary>Shorter words are like too many names.</summary>
    private const int MinCloseLength = 4;

    private static readonly Dictionary<string, string> Words = new()
    {
        [PublicationKinds.Game] = "artifact artifacts",
        [PublicationKinds.Story] = "story stories",
        [PublicationKinds.Poem] = "poem poems poetry",
        [PublicationKinds.Image] = "image images picture pictures illustration",
        [PublicationKinds.Track] = "music track tracks song songs",
        ["gamepad"] = "gamepad controller",
        ["touch"] = "touch phone mobile"
    };

    public static string Of(GameRecord game) => string.Join('\n',
        new[] { game.Title, game.Work?.Author, Words.GetValueOrDefault(game.Kind) }
            .Concat(game.Tags)
            .Concat(game.InputDevices.Select(key => Words.GetValueOrDefault(key, key)))
            .Where(name => !string.IsNullOrWhiteSpace(name)));

    /// <summary>Category matches use JSONB containment, so the active profile's category index is usable.</summary>
    public static IQueryable<GameReleaseRecord> InCategory(this IQueryable<GameReleaseRecord> releases, string category)
    {
        var filter = JsonSerializer.Serialize(new { categories = new[] { category } });
        return releases.Where(r => r.IsValidated && r.ArtifactJson != null && EF.Functions.JsonContains(r.ArtifactJson, filter));
    }

    /// <summary>The titles that have every word, or with <paramref name="close"/> a name close to it.</summary>
    /// <param name="kind">The kind of every one of <paramref name="games"/>.</param>
    /// <param name="makers">Whom the viewer sees.</param>
    /// <param name="releases">Only categories of active releases can match a search word.</param>
    public static IQueryable<GameRecord> Named(this IQueryable<GameRecord> games, IReadOnlyList<string> words,
        bool close, CatalogLabels offered, string kind, IQueryable<Profile> makers, IQueryable<GameReleaseRecord> releases)
    {
        foreach (var word in words)
        {
            // Older editions have the original "image" synonyms in their frozen search text.
            if (kind == PublicationKinds.Image && word.ToLowerInvariant() is "graphic" or "graphics") continue;
            var key = word.ToLowerInvariant();
            var category = kind == PublicationKinds.Game && key is "game" or "games"
                ? releases.Where(r => r.IsValidated && (r.ArtifactJson == null ||
                    EF.Functions.JsonContains(r.ArtifactJson, """{"action":"play"}""") ||
                    EF.Functions.JsonContains(r.ArtifactJson, """{"categories":["game"]}""")))
                : releases.InCategory(key);
            var labels = offered.Named(kind, word, close);
            var pattern = Containing(word);
            games = close && word.Length >= MinCloseLength
                ? games.Where(g => EF.Functions.ILike(g.LiveNames, pattern, "\\") ||
                    EF.Functions.TrigramsWordSimilarity(word, g.LiveNames) >= Close ||
                    category.Any(r => r.GameId == g.Id && r.Id == g.ActiveReleaseId) ||
                    g.LiveLabels.Any(label => labels.Contains(label)) ||
                    makers.Any(p => p.Id == g.WorkspaceId && (EF.Functions.ILike("@" + p.Handle, pattern, "\\") ||
                        EF.Functions.ILike(p.Name!, pattern, "\\") ||
                        EF.Functions.TrigramsWordSimilarity(word, p.Handle + " " + p.Name) >= Close)))
                : games.Where(g => EF.Functions.ILike(g.LiveNames, pattern, "\\") ||
                    EF.Functions.ILike(g.LiveDescription, pattern, "\\") ||
                    category.Any(r => r.GameId == g.Id && r.Id == g.ActiveReleaseId) ||
                    g.LiveLabels.Any(label => labels.Contains(label)) ||
                    makers.Any(p => p.Id == g.WorkspaceId && (EF.Functions.ILike("@" + p.Handle, pattern, "\\") ||
                        EF.Functions.ILike(p.Name!, pattern, "\\"))));
        }
        return games;
    }

    /// <summary>The <c>ILIKE</c> pattern, with <c>\</c> as its escape, for a text that contains this word.</summary>
    public static string Containing(string word) =>
        "%" + word.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    /// <summary>The titles that every one of <paramref name="filters"/> lets through.</summary>
    public static IQueryable<GameRecord> Labelled(this IQueryable<GameRecord> games, IEnumerable<LabelFilter> filters)
    {
        foreach (var (labels, without) in filters)
            games = without
                ? games.Where(g => !g.LiveLabels.Any(label => labels.Contains(label)))
                : games.Where(g => g.LiveLabels.Any(label => labels.Contains(label)));
        return games;
    }
}
