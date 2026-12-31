using System.Text.Json;

namespace Ayrport.Application.Publishing;

/// <summary>
/// What a version says about single files, for the title's page: which ones an AI model made (LIST-13), and whose they are when they aren't of
/// those who made the work. It has numbers instead of names, because a title for sale has the same page.
/// </summary>
/// <param name="ByAi">How many files of each kind an AI model made.</param>
/// <param name="PartlyByAi">How many have something in them that one made.</param>
/// <param name="More">How many credits there are beyond the first <see cref="MaxCredits"/>.</param>
public sealed record WorkFileNotes(IReadOnlyDictionary<string, int>? ByAi, IReadOnlyDictionary<string, int>? PartlyByAi,
    IReadOnlyList<WorkFileCredit>? Credits, int? More = null)
{
    public const int MaxCredits = 50;
    private const int MaxPeople = 20, MaxOrigins = 20;

    private static readonly string[] Ai = ["trainedAlgorithmicMedia"], Partly = ["compositeWithTrainedAlgorithmicMedia", "compositeSynthetic"];

    /// <summary>In the order in which a page names them. The player has the same ones.</summary>
    private static readonly string[] Kinds = ["picture", "sound", "film", "game", "page", "text", "code", "font", "other"];

    /// <summary>Null when it says nothing about any.</summary>
    public static WorkFileNotes? Of(JsonElement contents)
    {
        if (!contents.TryGetProperty("files", out var list)) return null;
        var files = list.Deserialize<IReadOnlyList<Said>>(WorkContents.Json)!;
        var credits = files.Where(file => file.Creators is not null || file.Copyright is not null || file.License is not null || file.Origin is not null)
            .GroupBy(file => JsonSerializer.Serialize(new { file.Creators, file.Copyright, file.License })).ToArray();
        var notes = new WorkFileNotes(Count(files.Where(file => Ai.Contains(file.DigitalSourceType))), Count(files.Where(file => Partly.Contains(file.DigitalSourceType))),
            credits.Length == 0 ? null : [.. credits.Take(MaxCredits).Select(files => Credit([.. files]))],
            credits.Length > MaxCredits ? credits.Length - MaxCredits : null);
        return notes is { ByAi: null, PartlyByAi: null, Credits: null } ? null : notes;
    }

    private static WorkFileCredit Credit(IReadOnlyList<Said> files) => new(Count(files)!, files[0].Creators is { } people ? [.. people.Take(MaxPeople)] : null,
        files[0].Copyright, files[0].License is { } license ? license with { File = null } : null,
        files.Select(file => file.Origin).OfType<string>().Distinct().Take(MaxOrigins).ToArray() is { Length: > 0 } origins ? origins : null);

    private static IReadOnlyDictionary<string, int>? Count(IEnumerable<Said> files)
    {
        var counts = files.CountBy(Kind).OrderBy(kind => Array.IndexOf(Kinds, kind.Key)).ToDictionary();
        return counts.Count > 0 ? counts : null;
    }

    private static string Kind(Said file) => file.Type.Split(';')[0].Trim().ToLowerInvariant() switch
    {
        // Godot packs a whole game into this one.
        _ when file.Path.EndsWith(".pck", StringComparison.OrdinalIgnoreCase) => "game",
        var name when name.StartsWith("image/", StringComparison.Ordinal) => "picture",
        var name when name.StartsWith("audio/", StringComparison.Ordinal) => "sound",
        var name when name.StartsWith("video/", StringComparison.Ordinal) => "film",
        var name when name.StartsWith("font/", StringComparison.Ordinal) => "font",
        "text/html" => "page",
        "text/javascript" or "text/css" or "application/wasm" => "code",
        // It often has the words of a work, such as a story's.
        "application/json" => "text",
        var name when name.StartsWith("text/", StringComparison.Ordinal) => "text",
        _ => "other"
    };

    private sealed record Said(string Path, string Type, string? DigitalSourceType = null, IReadOnlyList<WorkCreator>? Creators = null, string? Copyright = null,
        WorkLicense? License = null, string? Origin = null);
}

/// <summary>Files of which a version says the same.</summary>
/// <param name="Files">How many there are of each kind.</param>
/// <param name="Origins">The addresses that they were taken from.</param>
public sealed record WorkFileCredit(IReadOnlyDictionary<string, int> Files, IReadOnlyList<WorkCreator>? Creators, string? Copyright, WorkLicense? License,
    IReadOnlyList<string>? Origins);
