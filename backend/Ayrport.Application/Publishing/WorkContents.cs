using System.Buffers;
using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Ayrport.Format;

namespace Ayrport.Application.Publishing;

/// <summary>
/// What a version says about itself: its <c>ayr.json</c> in the format's own words, with notes in place of the list of its files. A version
/// is taken in only when its list is right, so this reads what is stored without checking it again, and skips members that
/// nobody here knows. Its maker wrote all of it: it is text, and proves nothing.
/// </summary>
public sealed record WorkContents
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public Guid Id { get; init; }
    public string Version { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string Language { get; init; } = "";
    public IReadOnlyDictionary<string, WorkTranslation>? Translations { get; init; }
    public IReadOnlyList<WorkCreator> Creators { get; init; } = [];
    public string? Copyright { get; init; }
    public WorkLicense? License { get; init; }
    public string? Date { get; init; }
    public string? Changes { get; init; }
    public string? Homepage { get; init; }
    public IReadOnlyList<WorkOrigin>? BasedOn { get; init; }
    public WorkCover Cover { get; init; } = new("", "");
    public string? Color { get; init; }
    public string? Action { get; init; }
    public IReadOnlyList<string>? Categories { get; init; }
    public IReadOnlyList<string>? Tags { get; init; }
    public string Entry { get; init; } = "";
    public ContentRating Content { get; init; } = ContentRating.Unknown;
    public WorkAccessibility? Accessibility { get; init; }
    public WorkDisplay? Display { get; init; }
    public IReadOnlyList<string>? Requires { get; init; }
    public IReadOnlyList<string>? Uses { get; init; }
    public IReadOnlyList<WorkChapter> Chapters { get; init; } = [];
    public IReadOnlyList<WorkPreview> Previews { get; init; } = [];
    public IReadOnlyList<WorkBoard> Boards { get; init; } = [];
    public IReadOnlyList<WorkAchievement> Achievements { get; init; } = [];

    /// <summary>What it says about single files.</summary>
    [JsonPropertyName(NotesName)]
    public WorkFileNotes? Notes { get; init; }

    /// <summary>A name that isn't the format's, so it has its owner in front. In a file it means nothing.</summary>
    private const string NotesName = "ayrport.org:files";

    /// <summary>What is stored of a contents list: everything but <c>files</c>, which has a table of its own, and what it says about them in short.</summary>
    public static string Keep(JsonElement contents)
    {
        var kept = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(kept))
        {
            writer.WriteStartObject();
            foreach (var member in contents.EnumerateObject().Where(member => member.Name is not ("files" or NotesName))) member.WriteTo(writer);
            if (WorkFileNotes.Of(contents) is { } notes)
            {
                writer.WritePropertyName(NotesName);
                JsonSerializer.Serialize(writer, notes, Json);
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(kept.WrittenSpan);
    }

    /// <summary>What is stored, as its maker wrote it.</summary>
    public static JsonElement Written(string kept)
    {
        var list = JsonNode.Parse(kept)!.AsObject();
        list.Remove(NotesName);
        return JsonSerializer.SerializeToElement(list);
    }

    public static WorkContents Read(string kept) => JsonSerializer.Deserialize<WorkContents>(kept, Json)!;

    /// <summary>Some of it for an answer, in the format's words: a member that the file doesn't have is left out, not null.</summary>
    public static JsonElement Say<T>(T part) => JsonSerializer.SerializeToElement(part, Json);

    /// <summary>The file that an address inside a work opens: an <c>entry</c> can have a query and a fragment after the name.</summary>
    public static string Page(string entry) => entry.Split('?', '#')[0];

    /// <summary>Whether the work can use this service, or a part of an installation that has one.</summary>
    public bool Asks(string service) => Requires?.Contains(service) == true || Uses?.Contains(service) == true;

    /// <summary>
    /// The one type of work that it says it is, by its categories and its action: a <see cref="CommercialTypes"/> value, or
    /// null when it names none, several or one that has no type here. Before a sale, a reviewer in Accounts approves it for the
    /// exact version.
    /// </summary>
    public string? CommercialType()
    {
        var types = (Categories ?? []).Select(category => category switch
        {
            "game" => CommercialTypes.Game,
            "story" => CommercialTypes.Story,
            "poem" => CommercialTypes.Poem,
            "music" or "audio" => CommercialTypes.Track,
            "picture" => CommercialTypes.Image,
            "film" or "animation" => "",
            _ => null
        }).Where(type => type is not null).Distinct().ToArray();
        if (types is not [{ Length: > 0 } type]) return null;
        return Action is null or "explore" || Action == type switch
        {
            CommercialTypes.Game => "play",
            CommercialTypes.Track => "listen",
            CommercialTypes.Image => "view",
            _ => "read"
        } ? type : null;
    }
}

/// <summary>The types that a title for sale can have. Accounts has the same ones.</summary>
public static class CommercialTypes
{
    public const string Game = "game";
    public const string Story = "story";
    public const string Poem = "poem";
    public const string Image = "image";
    public const string Track = "track";
}

public sealed record WorkTranslation(string Title, string Description);
public sealed record WorkCreator(string Name, string? Role = null, string? Homepage = null);

/// <param name="File">Where its text is among the files of the work.</param>
public sealed record WorkLicense(string? Spdx = null, string? Name = null, string? File = null);
public sealed record WorkOrigin(string Title, IReadOnlyList<WorkCreator> Creators, Guid? Id = null, WorkLicense? License = null,
    string? Homepage = null);
public sealed record WorkCover(string File, string Alt);
public sealed record WorkAccessibility(IReadOnlyList<string> Features, IReadOnlyList<string> Hazards, IReadOnlyList<string> Controls,
    string? Summary = null);
public sealed record WorkDisplay(string? Layout = null, IReadOnlyList<string>? Inputs = null, string? Sound = null, string? HowTo = null)
{
    public const string AnyLayout = "any";
}

/// <param name="Entry">The address inside the work that opens it.</param>
public sealed record WorkChapter(string Id, string Title, string Entry);

/// <summary>A chapter without its address, which would tell what a title for sale has inside.</summary>
public sealed record ChapterName(string Id, string Title)
{
    public static ChapterName Of(WorkChapter chapter) => new(chapter.Id, chapter.Title);
}

/// <param name="ContinueAt">The chapter that goes on where an excerpt ends.</param>
/// <param name="Files">What it loads, when it says so. A title for sale has to.</param>
public sealed record WorkPreview(string Id, string Mode, string Title, int Seconds, string Entry, string? Objective = null,
    string? ContinueAt = null, IReadOnlyList<string>? Files = null)
{
    public const string Challenge = "challenge";
    public const string Excerpt = "excerpt";

    [JsonIgnore]
    public bool IsChallenge => Mode == Challenge;
}

public sealed record WorkBoard(string Id, string Title, string Order, string Format, int Decimals = 0)
{
    [JsonIgnore]
    public bool LowestFirst => Order == "lowest";
}

public sealed record WorkAchievement(string Id, string Title, string Description, bool Hidden);

/// <summary>One file of a version.</summary>
/// <param name="Type">The media type that its maker gave it, which browsers get.</param>
/// <param name="IsOpen">It has an <see cref="OpenLicenses">open license</see> of its own, such as an engine or a font: no part of what somebody sells.</param>
public sealed record ReleaseFile(string Path, long Bytes, string Sha256, string Type, bool IsOpen = false);

/// <summary>Licenses that let everybody pass a file on and sell it, so that a preview gives nothing away with one.</summary>
public static class OpenLicenses
{
    private static readonly FrozenSet<string> Names = new[]
    {
        "0BSD", "Apache-2.0", "BSD-2-Clause", "BSD-3-Clause", "BSL-1.0", "CC-BY-3.0", "CC-BY-4.0", "CC-BY-SA-3.0", "CC-BY-SA-4.0",
        "CC0-1.0", "ISC", "MIT", "MIT-0", "MPL-2.0", "OFL-1.1", "Unlicense", "Zlib"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <param name="spdx">An SPDX expression. Every license in it has to be open, also where one of them could be chosen.</param>
    public static bool Cover(string? spdx) => spdx?.Split([' ', '(', ')'], StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } words &&
        words.All(word => word is "OR" or "AND" || Names.Contains(word));
}

/// <summary>A version whose every file was compared with its contents list, on the way to become a release.</summary>
/// <param name="Contents"><see cref="WorkContents.Keep"/>.</param>
/// <param name="PackageBytes">The size of the file that people download, which has no source part.</param>
/// <param name="SourceBytes">The size of the whole file as it was uploaded, when it has a source part; otherwise 0.</param>
public sealed record CheckedWork(string Contents, string Fingerprint, string Sha256, IReadOnlyList<ReleaseFile> Files,
    long PackageBytes, long SourceBytes)
{
    /// <summary>What it takes of the workspace's storage: its files, and the uploaded file while it is kept for its source.</summary>
    public long Bytes => Files.Sum(file => file.Bytes) + SourceBytes;
}

/// <summary>Where the packed files of a release are, beside its own: a name that no file of a work can have (ZIP-15).</summary>
public static class ReleasePackages
{
    /// <summary>What people download: the version without its source part.</summary>
    public const string Work = "__ayr/work.ayr";

    /// <summary>The file as it was uploaded, for the people who edit the title. Only there when it has a source part.</summary>
    public const string Source = "__ayr/source.ayr";
}
