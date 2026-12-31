using Ayrport.Application.Publishing;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// What people call a title, for the catalog's search: its name, who made it, its categories and tags, and what it is played
/// with, in the words people type. The search reads this text, the description, the names of the title's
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
        ["play"] = "game games",
        ["gamepad"] = "gamepad controller",
        ["touch"] = "touch phone mobile"
    };

    public static string Of(WorkRecord work) => string.Join('\n',
        new[] { work.Title, Words.GetValueOrDefault(work.Action ?? "") }
            .Concat(work.Creators).Concat(work.Categories).Concat(work.Tags)
            .Concat(work.Inputs.Select(input => Words.GetValueOrDefault(input, input)))
            .Where(name => !string.IsNullOrWhiteSpace(name)));

    /// <summary>What a list can have at all: published titles with an active version.</summary>
    public static IQueryable<WorkRecord> Published(this IQueryable<WorkRecord> works, IQueryable<WorkReleaseRecord> releases) =>
        works.Where(g => g.IsPublished && g.HiddenAt == null && g.RetiredAt == null &&
            releases.Any(r => r.WorkId == g.Id && r.Id == g.ActiveReleaseId && r.IsValidated));

    /// <summary>The titles that have every word, or with <paramref name="close"/> a name close to it.</summary>
    /// <param name="makers">Whom the viewer sees.</param>
    public static IQueryable<WorkRecord> Named(this IQueryable<WorkRecord> works, IReadOnlyList<string> words,
        bool close, CatalogLabels offered, IQueryable<Profile> makers)
    {
        foreach (var word in words)
        {
            var labels = offered.Named(word, close);
            var pattern = Containing(word);
            works = close && word.Length >= MinCloseLength
                ? works.Where(g => EF.Functions.ILike(g.Names, pattern, "\\") ||
                    EF.Functions.TrigramsWordSimilarity(word, g.Names) >= Close ||
                    g.Labels.Any(label => labels.Contains(label)) ||
                    makers.Any(p => p.Id == g.WorkspaceId && (EF.Functions.ILike("@" + p.Handle, pattern, "\\") ||
                        EF.Functions.ILike(p.Name!, pattern, "\\") ||
                        EF.Functions.TrigramsWordSimilarity(word, p.Handle + " " + p.Name) >= Close)))
                : works.Where(g => EF.Functions.ILike(g.Names, pattern, "\\") ||
                    EF.Functions.ILike(g.Description, pattern, "\\") ||
                    g.Labels.Any(label => labels.Contains(label)) ||
                    makers.Any(p => p.Id == g.WorkspaceId && (EF.Functions.ILike("@" + p.Handle, pattern, "\\") ||
                        EF.Functions.ILike(p.Name!, pattern, "\\"))));
        }
        return works;
    }

    /// <summary>The <c>ILIKE</c> pattern, with <c>\</c> as its escape, for a text that contains this word.</summary>
    public static string Containing(string word) =>
        "%" + word.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    /// <summary>The titles that every one of <paramref name="filters"/> lets through.</summary>
    public static IQueryable<WorkRecord> Labelled(this IQueryable<WorkRecord> works, IEnumerable<LabelFilter> filters)
    {
        foreach (var (labels, without) in filters)
            works = without
                ? works.Where(g => !g.Labels.Any(label => labels.Contains(label)))
                : works.Where(g => g.Labels.Any(label => labels.Contains(label)));
        return works;
    }
}
