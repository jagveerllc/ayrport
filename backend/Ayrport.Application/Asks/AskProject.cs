using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;

namespace Ayrport.Application.Asks;

/// <summary>A text file before and after somebody asked for a change. Null: there was none, or there is none any more.</summary>
public sealed record FileChange(string Path, string? Before, string? After);

/// <summary>Lines that the model wants to have instead of others. With an empty <paramref name="Find"/> it is a new file.</summary>
public sealed record AskEdit(string Path, string Find, string Replace);

/// <summary>What the model wants doesn't fit the project. The message is for the model, which gets one more try.</summary>
public sealed class MisfitException(string message) : Exception(message);

/// <summary>
/// The project of a draft while the model works on it. Each change gives another one and leaves this as it is. The model never gets
/// to change what isn't text, what a build made, the SDK, or what only the person may say about the work (<see cref="AskContents"/>).
/// </summary>
public sealed class AskProject
{
    /// <summary>What the person and the model have agreed on.</summary>
    public const string Plan = WorkProject.Source + "plan.md";

    /// <summary>How the test goes through the work, in the steps of <c>ayrport test --route</c>.</summary>
    public const string Route = WorkProject.Source + "route.json";

    private const int MaxFileText = 400_000;

    private static readonly HashSet<string> Writes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".html", ".css", ".js", ".mjs", ".json", ".svg", ".txt", ".md", ".vtt", ".csv", ".xml",
        ".ts", ".tsx", ".jsx", ".glsl", ".gd", ".tscn", ".tres", ".gdshader", ".godot", ".cfg"
    };

    private readonly SortedDictionary<string, string> texts;
    private readonly SortedDictionary<string, string> others;
    private readonly IReadOnlySet<string> made;

    /// <param name="project">A valid one (<see cref="WorkProject.Valid"/>).</param>
    public AskProject(JsonElement project)
    {
        (texts, others) = (new(StringComparer.Ordinal), new(StringComparer.Ordinal));
        foreach (var (path, file) in WorkProject.Files(project))
            if (file.TryGetProperty("text", out var text)) texts[path] = text.GetString()!;
            else others[path] = file.GetProperty("sha256").GetString()!;
        var build = WorkProject.Build(project);
        (Built, made) = (build is not null, build?.Made ?? new HashSet<string>());
    }

    private AskProject(AskProject from)
    {
        (texts, others) = (new(from.texts, StringComparer.Ordinal), new(from.others, StringComparer.Ordinal));
        (Built, made) = (from.Built, from.made);
    }

    /// <summary>What plays is built from <c>source/</c>, and a change there needs another build.</summary>
    public bool Built { get; }

    public IReadOnlyDictionary<string, string> Texts => texts;

    /// <summary>The files that aren't text, which the model knows only by their names.</summary>
    public IEnumerable<string> Others => others.Keys;

    /// <summary>
    /// The pictures and recordings, but for those that a build made, under the names that a page has for them, with what they show or say.
    /// </summary>
    public IReadOnlyList<(string Path, string Says)> Media
    {
        get
        {
            var said = About(WorkProject.Contents, "").Concat(About(WorkProject.SourceList, WorkProject.Source))
                .GroupBy(file => file.Path).ToDictionary(files => files.Key, files => files.First().Says, StringComparer.Ordinal);
            return [.. others.Keys.Where(path => MediaFiles.Contains(System.IO.Path.GetExtension(path)) && !made.Contains(path)).Order(StringComparer.Ordinal)
                // Words that look as if they had a key or a password in them stay here.
                .Select(path => (Named(path), said.GetValueOrDefault(path, "") is var says && ProviderInputs.Sensitive(says) ? "" : says))];

            // What builds a page copies this folder to where the page is.
            static string Named(string path) => path.StartsWith("source/public/", StringComparison.Ordinal) ? path["source/public/".Length..] : path;

            // Each list has its own names for its files (SRC-2).
            IEnumerable<(string Path, string Says)> About(string list, string folder) =>
                (AskContents.Read(texts.GetValueOrDefault(list))?["files"] as JsonArray ?? []).OfType<JsonObject>().Select(file => (folder + Text(file, "path"),
                    string.Join(' ', new[] { Text(file, "description"), texts.GetValueOrDefault(folder + Text(file, "transcript")) is { } words ? $"It says: “{words.Trim()}”" : "" }
                        .Where(part => part.Length > 0))));

            static string Text(JsonObject file, string name) => file[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
        }
    }

    /// <summary>What the work says about one of its files. Null: that can't be read, or is more than any program would write.</summary>
    public static SaidOfFile? Said(JsonElement project, string path)
    {
        var (name, folder) = path.StartsWith(WorkProject.Source, StringComparison.Ordinal) ? (WorkProject.SourceList, WorkProject.Source) : (WorkProject.Contents, "");
        if (AskContents.Read(WorkProject.Text(project, name)) is not { } list) return null;
        var cover = folder.Length == 0 && list["cover"] is JsonObject shown && shown["file"]?.ToString() == path ? shown["alt"]?.ToString() : null;
        var said = new SaidOfFile(AskContents.File(list, path[folder.Length..]), cover ?? "");
        return (said.File?.ToJsonString().Length ?? 0) + said.Alt.Length > MaxSaid ? null : said;
    }

    private const int MaxSaid = 40_000;

    private static readonly HashSet<string> MediaFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".avif", ".gif", ".mp3", ".wav", ".ogg", ".m4a", ".flac", ".mp4", ".webm"
    };

    /// <summary>What the model may read and write.</summary>
    public IEnumerable<KeyValuePair<string, string>> Open => texts.Where(file => Refusal(file.Key) is null);

    /// <summary>Whether anything changed that plays, and not only what is said about the work.</summary>
    public bool PlaysLike(AskProject other) => Playing().SequenceEqual(other.Playing());

    private IEnumerable<KeyValuePair<string, string>> Playing() =>
        texts.Where(file => !file.Key.StartsWith(WorkProject.Source, StringComparison.Ordinal))
            .Select(file => file.Key == WorkProject.Contents ? new(file.Key, AskContents.Played(file.Value)) : file)
            .Concat(others.Where(file => !file.Key.StartsWith(WorkProject.Source, StringComparison.Ordinal)));

    /// <summary>The project with these changes, all or none.</summary>
    /// <exception cref="MisfitException">One doesn't fit.</exception>
    public AskProject With(IReadOnlyList<AskEdit> edits)
    {
        var next = new AskProject(this);
        foreach (var edit in edits)
        {
            if (Refusal(edit.Path) is { } refusal) throw new MisfitException($"{edit.Path}: {refusal}");
            if (!next.texts.TryGetValue(edit.Path, out var text))
            {
                if (edit.Find.Length > 0) throw new MisfitException($"There is no file {edit.Path}. For a new file, \"find\" is empty.");
                next.Write(edit.Path, Whole(edit.Replace));
                continue;
            }
            if (edit.Find.Length == 0)
            {
                if (text.Length > 0) throw new MisfitException($"{edit.Path} is there already. Say in \"find\" which part of it changes.");
                next.Write(edit.Path, Whole(edit.Replace));
                continue;
            }
            var at = text.IndexOf(edit.Find, StringComparison.Ordinal);
            if (at < 0) throw new MisfitException($"This \"find\" isn't in {edit.Path}: {Start(edit.Find)}");
            if (text.IndexOf(edit.Find, at + 1, StringComparison.Ordinal) >= 0)
                throw new MisfitException($"This \"find\" is in {edit.Path} more than once, so take more of the text around it: {Start(edit.Find)}");
            var end = at + edit.Find.Length;
            // A line that goes takes its end along.
            if (edit.Replace.Length == 0 && end < text.Length && text[end] == '\n' && (at == 0 || text[at - 1] == '\n')) end++;
            next.Write(edit.Path, string.Concat(text.AsSpan(0, at), edit.Replace, text.AsSpan(end)));
        }
        return next.Settled(this);

        static string Whole(string text) => text.Length == 0 || text[^1] == '\n' ? text : text + "\n";
        static string Start(string text) => JsonSerializer.Serialize(text.Length > 120 ? text[..120] + "…" : text, AskContents.Readable);
    }

    /// <summary>The project with these files as they are here, whatever was in them before.</summary>
    /// <exception cref="MisfitException">One can't be in it.</exception>
    public AskProject WithFiles(IEnumerable<KeyValuePair<string, string>> files, Action<JsonObject>? describe = null)
    {
        var next = new AskProject(this);
        foreach (var (path, text) in files)
        {
            if (Refusal(path) is { } refusal) throw new MisfitException($"{path}: {refusal}");
            next.Write(path, text);
        }
        if (describe is not null && AskContents.Read(next.texts.GetValueOrDefault(WorkProject.Contents)) is { } list)
        {
            describe(list);
            next.texts[WorkProject.Contents] = AskContents.Print(list);
        }
        return next.Settled(this);
    }

    private void Write(string path, string text)
    {
        if (text.Contains('\0') || text.Length > MaxFileText) throw new MisfitException($"{path} is too long or has characters that no file can have.");
        texts[path] = text;
    }

    /// <summary>Completes what the model can't or mustn't do itself.</summary>
    private AskProject Settled(AskProject before)
    {
        if (before.texts.GetValueOrDefault(WorkProject.Contents) != texts.GetValueOrDefault(WorkProject.Contents) &&
            AskContents.Read(texts.GetValueOrDefault(WorkProject.Contents)) is null)
            throw new MisfitException("ayr.json has to be one JSON object without comments and without a member that is there twice.");

        // The SDK comes along where a page loads it.
        var sdk = !texts.ContainsKey(FormatSdk.Name) && !Built &&
            texts.Any(file => Plays(file.Key) && file.Value.Contains(FormatSdk.Name, StringComparison.Ordinal));
        if (sdk) texts[FormatSdk.Name] = FormatSdk.Text;
        // A source part has a list of its own (SRC-1).
        if (!texts.ContainsKey(WorkProject.SourceList) && texts.Keys.Concat(others.Keys).Any(path => path.StartsWith(WorkProject.Source, StringComparison.Ordinal)))
            texts[WorkProject.SourceList] = "{\n  \"kind\": \"web\"\n}\n";

        var written = texts.Where(file => file.Key is not (WorkProject.Contents or WorkProject.SourceList or FormatSdk.Name or Plan or Route) &&
                before.texts.GetValueOrDefault(file.Key) != file.Value)
            .Select(file => (Path: file.Key, New: string.IsNullOrWhiteSpace(before.texts.GetValueOrDefault(file.Key)))).ToLookup(file => Plays(file.Path));
        if (AskContents.Read(texts.GetValueOrDefault(WorkProject.Contents)) is { } list)
        {
            var print = list.ToJsonString();
            if (AskContents.Read(before.texts.GetValueOrDefault(WorkProject.Contents)) is { } old && AskContents.Overstep(list, old) is { } member)
                throw new MisfitException($"\"{member}\" in ayr.json is only for the person to say, in the forms under Publish. Leave it as it is, and say so in \"note\" when the request is about it.");
            AskContents.SayWhoMade(list, written[true]);
            if (sdk) FormatSdk.Describe(list);
            // As it stood where nothing of it had to change.
            if (list.ToJsonString() != print) texts[WorkProject.Contents] = AskContents.Print(list);
        }
        // The source has its own list, with names of its own (SRC-2). What is built from it says so too, once it is built.
        if (written[false].Any() && AskContents.Read(texts.GetValueOrDefault(WorkProject.SourceList)) is { } source)
        {
            var print = source.ToJsonString();
            AskContents.SayWhoMade(source, written[false].Select(file => (file.Path[WorkProject.Source.Length..], file.New)));
            if (source.ToJsonString() != print) texts[WorkProject.SourceList] = AskContents.Print(source);
        }

        var project = ToJson();
        if (!WorkProject.Valid(project)) throw new MisfitException("Two files have the same name, or one has the name of a folder.");
        if (Encoding.UTF8.GetByteCount(project.GetRawText()) > WorkDrafts.MaxBytes) throw new MisfitException("The project is too large with this.");
        return this;
    }

    private static bool Plays(string path) => path != WorkProject.Contents && !path.StartsWith(WorkProject.Source, StringComparison.Ordinal);

    private string? Refusal(string path) =>
        path == WorkProject.SourceList ? "Studio writes this file itself." :
        path == FormatSdk.Name || path.EndsWith("/" + FormatSdk.Name, StringComparison.Ordinal) ? "This is the SDK. It is there and stays as it is." :
        made.Contains(path) ? "A build makes this file. Change what is in source/." :
        others.ContainsKey(path) ? "This isn't a text file, so it stays as it is." :
        PackagePath.Refusal(path) is not null ? "No file of a work can have this name." :
        texts.ContainsKey(path) || Writes.Contains(Path.GetExtension(path)) ? null : "Only text files can be written.";

    /// <summary>As Studio keeps it, but for the order of the files.</summary>
    public JsonElement ToJson() => JsonSerializer.SerializeToElement(new
    {
        files = texts.Select(file => (object)new { path = file.Key, text = file.Value })
            .Concat(others.Select(file => (object)new { path = file.Key, sha256 = file.Value }))
    }, AskContents.Readable);

    public static IReadOnlyList<FileChange> Between(AskProject before, AskProject after) =>
        [.. before.texts.Keys.Union(after.texts.Keys).Order(StringComparer.Ordinal)
            .Select(path => new FileChange(path, before.texts.GetValueOrDefault(path), after.texts.GetValueOrDefault(path)))
            .Where(file => file.Before != file.After)];
}

/// <summary>
/// <c>ayr.json</c>, where the model writes what the work is and, when it is told, who made it. Which version this is, what others may do with
/// it and for whom it is stay the person's to say.
/// </summary>
internal static class AskContents
{
    internal static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    /// <summary>What only the person says, about the work and about one of its files.</summary>
    private static readonly string[] Persons = ["format", "id", "version", "date", "source", "license", "content"];
    private static readonly string[] PersonsOfFile = ["license", "digitalSourceType"];

    private static readonly string[] Credits = ["creators", "copyright", "homepage", "basedOn", "changes"];
    private static readonly string[] CreditsOfFile = ["creators", "copyright", "origin"];

    /// <summary>What a person reads who chooses a work, and nobody meets while it plays.</summary>
    private static readonly string[] Words = ["title", "description", "translations", "tags", "categories", "action", "color", "accessibility"];

    internal static JsonObject? Read(string? text)
    {
        if (text is null) return null;
        try
        {
            var list = JsonNode.Parse(text, documentOptions: Strict) as JsonObject;
            // Half of a surrogate pair comes out only when it is written.
            _ = list?.ToJsonString();
            return list;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>As the web app writes it.</summary>
    internal static string Print(JsonObject list) => list.ToJsonString(Readable) + "\n";

    internal static string Played(string text)
    {
        if (Read(text) is not { } list) return text;
        foreach (var name in Persons.Concat(Credits).Concat(Words)) list.Remove(name);
        foreach (var file in Files(list)) foreach (var name in PersonsOfFile.Concat(CreditsOfFile).Append("description")) file.Remove(name);
        return list.ToJsonString();
    }

    /// <summary>What was changed that only the person may change, if anything was.</summary>
    internal static string? Overstep(JsonObject list, JsonObject before)
    {
        if (Changed(list, before, Persons) is { } member) return member;
        var now = Files(list).Where(file => Path(file) is not null).DistinctBy(Path).ToDictionary(file => Path(file)!, StringComparer.Ordinal);
        var known = Files(before).Where(file => Path(file) is not null).DistinctBy(Path).ToDictionary(file => Path(file)!, StringComparer.Ordinal);
        return now.Keys.Union(known.Keys).Select(path => Changed(now.GetValueOrDefault(path), known.GetValueOrDefault(path), PersonsOfFile)).FirstOrDefault(name => name is not null);

        static string? Changed(JsonObject? now, JsonObject? before, string[] names) =>
            names.FirstOrDefault(name => !JsonNode.DeepEquals(now?[name], before?[name]));
    }

    /// <summary>A tool that knows that a model made something says so in the file (LIST-13), in the words of the IPTC.</summary>
    internal static void SayWhoMade(JsonObject list, IEnumerable<(string Path, bool New)> written)
    {
        foreach (var (path, isNew) in written)
        {
            var entry = File(list, path);
            if (entry is null) Entries(list).Add(entry = new JsonObject { ["path"] = path });
            if (isNew) entry["digitalSourceType"] = "trainedAlgorithmicMedia";
            else if (entry["digitalSourceType"]?.ToString() != "trainedAlgorithmicMedia")
                entry["digitalSourceType"] = "compositeWithTrainedAlgorithmicMedia";
        }
    }

    internal static JsonObject? File(JsonObject list, string path) => Files(list).FirstOrDefault(file => Path(file) == path);

    private static JsonArray Entries(JsonObject list)
    {
        if (list["files"] is not JsonArray files) list["files"] = files = [];
        return files;
    }

    private static IEnumerable<JsonObject> Files(JsonObject list) => (list["files"] as JsonArray ?? []).OfType<JsonObject>();

    private static string? Path(JsonObject file) => file["path"] is JsonValue value && value.TryGetValue<string>(out var path) ? path : null;
}
