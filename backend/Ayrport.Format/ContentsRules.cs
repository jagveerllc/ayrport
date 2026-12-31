using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ayrport.Format;

/// <summary>What the contents list has to say about the entries, and what a schema can't check of it.</summary>
internal static partial class ContentsRules
{
    [GeneratedRegex(@"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z")]
    private static partial Regex FormatVersion();

    /// <summary>VER-1 and VER-2, before any other rule for the list.</summary>
    public static void CheckVersion(JsonElement list)
    {
        if (Text(list, "format") is not { } format || !FormatVersion().IsMatch(format))
            throw AyrException.Refuse("VER-1", "The version of the format is missing or isn't one.", "/format");
        if (format.Split('.')[0] != AyrFile.Format.Split('.')[0])
            throw new AyrException(AyrAnswer.Version, "VER-2", "The file follows another version of the format.", format);
    }

    /// <summary>LIST-2 to LIST-6, LIST-14, ZIP-3, PRE-1, PRE-9 and ACC-1. Gives the entries their type and SHA-256.</summary>
    public static void Check(JsonElement list, IReadOnlyDictionary<string, AyrEntry> entries)
    {
        if (Schema.FaultInContents(list) is { } fault)
            throw AyrException.Refuse("LIST-2", "The contents list has a wrong or missing member.", fault);

        Match(Items(list, "files"), entries, "LIST-3");
        foreach (var entry in entries.Values)
            if (!entry.Stored && entry.Type is { } type && (type.StartsWith("audio/", StringComparison.Ordinal) ||
                type.StartsWith("video/", StringComparison.Ordinal)))
                throw AyrException.Refuse("ZIP-3", "A sound or a film is compressed.", entry.Name);

        foreach (var name in FilesNamed(list))
            if (!entries.ContainsKey(name))
                throw AyrException.Refuse("LIST-4", "The contents list names a file that isn't there.", name);

        var chapters = Items(list, "chapters").ToArray();
        var previews = Items(list, "previews").ToArray();
        foreach (var start in chapters.Concat(previews).Prepend(list).Select(place => Text(place, "entry")!))
            if (!entries.TryGetValue(Page(start), out var page) || page.Type != "text/html")
                throw AyrException.Refuse("LIST-5", "An entry isn't a page of the file.", start);
        foreach (var member in new[] { "chapters", "previews", "boards", "achievements" })
            if (Twice(Items(list, member).Select(item => Text(item, "id")!)) is { } id)
                throw AyrException.Refuse("LIST-6", "An ID is there twice in its list.", id);

        if (Text(list, "date") is { } date &&
            !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw AyrException.Refuse("LIST-14", "The date isn't a day of the calendar.", "/date");
        if (list.TryGetProperty("translations", out var translations) && Twice(translations.EnumerateObject()
            .Select(language => language.Name).Append(Text(list, "language")!), StringComparer.OrdinalIgnoreCase) is { } twice)
            throw AyrException.Refuse("LIST-14", "A language is there twice.", twice);

        CheckPreviews(previews, chapters, Text(list, "entry")!);
        foreach (var words in list.GetProperty("accessibility").EnumerateObject())
            if (words.Name is "features" or "hazards" or "controls" && words.Value.GetArrayLength() > 1 &&
                words.Value.EnumerateArray().Any(word => word.GetString() is "none" or "unknown"))
                throw AyrException.Refuse("ACC-1", "\"none\" and \"unknown\" must be alone in their list.",
                    $"/accessibility/{words.Name}");
    }

    /// <summary>SRC-2: the list of the source part against <paramref name="entries"/>, by their names without <c>source/</c>.</summary>
    public static void CheckSource(JsonElement list, IReadOnlyDictionary<string, AyrEntry> entries)
    {
        if (Schema.FaultInSource(list) is { } fault)
            throw AyrException.Refuse("SRC-1", "The list of the source part has a wrong or missing member.", fault);
        Match(Items(list, "files"), entries, "SRC-2");
    }

    /// <summary>
    /// Every entry is in the list exactly once with its size, and nothing else is. The SHA-256 is kept for the moment
    /// when the content is read (ZIP-20).
    /// </summary>
    private static void Match(IEnumerable<JsonElement> files, IReadOnlyDictionary<string, AyrEntry> entries, string rule)
    {
        foreach (var file in files)
        {
            var path = Text(file, "path")!;
            if (!entries.TryGetValue(path, out var entry))
                throw AyrException.Refuse(rule, "A file in the list isn't there, or doesn't belong into it.", path);
            if (entry.Sha256 is not null)
                throw AyrException.Refuse(rule, "A file is in the list twice.", path);
            if (file.GetProperty("size").GetDouble() != entry.Size)
                throw AyrException.Refuse(rule, "A file has another size than the list says.", path);
            entry.Sha256 = Text(file, "sha256");
            entry.Type = Text(file, "type");
        }
        if (entries.Values.FirstOrDefault(entry => entry.Sha256 is null) is { } unlisted)
            throw AyrException.Refuse(rule, "A file isn't in the list.", unlisted.Name);
    }

    /// <summary>LIST-4: the cover, transcripts, the texts of licenses, and what a preview may load.</summary>
    public static IEnumerable<string> FilesNamed(JsonElement list)
    {
        var files = Items(list, "files").ToArray();
        return files.Concat(Items(list, "basedOn")).Prepend(list)
            .Select(item => item.TryGetProperty("license", out var license) ? Text(license, "file") : null)
            .Concat(files.Select(file => Text(file, "transcript")))
            .Concat(Items(list, "previews").SelectMany(preview => Items(preview, "files")).Select(name => name.GetString()))
            .Append(list.TryGetProperty("cover", out var cover) ? Text(cover, "file") : null)
            .OfType<string>();
    }

    private static void CheckPreviews(JsonElement[] previews, JsonElement[] chapters, string entry)
    {
        var ids = chapters.Select(chapter => Text(chapter, "id")).ToHashSet();
        var starts = chapters.Select(chapter => Text(chapter, "entry")!).Append(entry).ToHashSet();
        foreach (var preview in previews)
        {
            var id = Text(preview, "id");
            var start = Text(preview, "entry")!;
            if (Text(preview, "continueAt") is { } chapter && !ids.Contains(chapter))
                throw AyrException.Refuse("PRE-1", "A preview goes on at a chapter that isn't there.", id);
            if (preview.TryGetProperty("files", out var files) &&
                files.EnumerateArray().All(file => file.GetString() != Page(start)))
                throw AyrException.Refuse("PRE-1", "The files of a preview are without its own page.", id);
            if (!starts.Add(start))
                throw AyrException.Refuse("PRE-9", "A preview starts where something else does.", id);
        }
    }

    /// <summary>The name of the page in an <c>entry</c>, without the query and the fragment.</summary>
    private static string Page(string entry) => entry.Split('?', '#')[0];

    private static string? Twice(IEnumerable<string> names, StringComparer? comparer = null)
    {
        var seen = new HashSet<string>(comparer ?? StringComparer.Ordinal);
        return names.FirstOrDefault(name => !seen.Add(name));
    }

    /// <summary>A text, or null when it is missing or something else.</summary>
    internal static string? Text(JsonElement item, string member) =>
        item.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IEnumerable<JsonElement> Items(JsonElement item, string member) =>
        item.TryGetProperty(member, out var value) ? value.EnumerateArray() : [];
}
