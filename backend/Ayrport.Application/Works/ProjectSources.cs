using System.Text.Json;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.Works;

public sealed record ProjectOptions(bool Enabled);

/// <summary>Check the persisted schema and bounded editor data. A draft may still have unresolved puzzles or links.</summary>
public static class GameProject
{
    public const string Compiler = "lantern-v1";

    private const string Art = "6332cdbe643a6f60bf697011427dda4a044683cae9ef984c79053a669737937d";
    private const long Safe = 9_007_199_254_740_991;

    // Match Lantern's isProject. Incomplete values must survive autosave, even when they block a build.
    public static bool Valid(JsonElement value) =>
        Fields(value, "format", "kit", "simulation", "seed", "jump", "progression", "assets", "bindings", "challenge", "levels") &&
        Text(value, "format") == "game/project.v1" && Text(value, "kit") == Compiler &&
        Text(value, "progression") == "checkpoint.v1" && Integer(value, "simulation", 1, 1) &&
        Integer(value, "seed") && Integer(value, "jump") &&
        value.TryGetProperty("assets", out var assets) && Fields(assets, "art") && Text(assets, "art") == Art &&
        value.TryGetProperty("bindings", out var bindings) && Fields(bindings, "left", "right", "jump", "restart") &&
        Text(bindings, "left") == "ArrowLeft" && Text(bindings, "right") == "ArrowRight" &&
        Text(bindings, "jump") == "Space" && Text(bindings, "restart") == "KeyR" &&
        value.TryGetProperty("challenge", out var challenge) && Fields(challenge, "slug", "objective", "seconds", "level") &&
        Integer(challenge, "seconds") && Line(challenge, "slug", 64) && Line(challenge, "objective", 200) &&
        Reference(challenge, "level") && Array(value, "levels", 1, 8, Level);

    private static bool Level(JsonElement level) =>
        Fields(level, "id", "name", "hint", "tiles", "entities", "rules") &&
        Line(level, "name", 40) && Line(level, "hint", 140) &&
        Array(level, "tiles", 10, 10, row => row.ValueKind == JsonValueKind.String && row.GetString() is { Length: 20 } tiles &&
            tiles.All(c => c is '#' or '.'), ids: false) &&
        Array(level, "entities", 0, 40, entity => Point(entity) && Text(entity, "kind") switch
        {
            "spawn" or "exit" or "plate" or "door" or "checkpoint" or "lantern" => Fields(entity, "id", "kind", "x", "y"),
            "platform" => Fields(entity, "id", "kind", "x", "y", "to") && entity.TryGetProperty("to", out var to) &&
                Fields(to, "x", "y") && Point(to),
            _ => false
        }) &&
        Array(level, "rules", 0, 16, rule => Integer(rule, "seconds") && Integer(rule, "count") &&
            Reference(rule, "door") && Text(rule, "trigger") switch
            {
                "plate" => Fields(rule, "id", "trigger", "source", "count", "door", "seconds") && Reference(rule, "source"),
                "collect" => Fields(rule, "id", "trigger", "count", "door", "seconds"),
                _ => false
            });

    public static bool Buildable(JsonElement value)
    {
        if (!Valid(value) || !Integer(value, "jump", 8, 16) || !Integer(value, "seed", 0, uint.MaxValue)) return false;
        var challenge = value.GetProperty("challenge");
        var levels = value.GetProperty("levels").EnumerateArray();
        if (!GameletDeclaration.IsSlug(Text(challenge, "slug")) || !Integer(challenge, "seconds", 5, 120) ||
            string.IsNullOrWhiteSpace(Text(challenge, "objective")) ||
            !levels.Any(level => Text(level, "id") == Text(challenge, "level"))) return false;
        foreach (var level in levels)
        {
            var entities = level.GetProperty("entities").EnumerateArray();
            bool Matches(string kind, string? id) => entities.Any(e => Text(e, "kind") == kind && Text(e, "id") == id);
            if (string.IsNullOrWhiteSpace(Text(level, "name")) || entities.Count(e => Text(e, "kind") == "spawn") != 1 ||
                entities.Count(e => Text(e, "kind") == "exit") != 1) return false;
            var rules = level.GetProperty("rules").EnumerateArray();
            var tiles = level.GetProperty("tiles");
            var occupied = new HashSet<(int X, int Y)>();
            bool Open((int X, int Y) position) => tiles[position.Y].GetString()![position.X] == '.';
            foreach (var entity in entities)
            {
                var cell = Cell(entity);
                if (!Open(cell) || !occupied.Add(cell)) return false;
                if (entity.TryGetProperty("to", out var to))
                {
                    var end = Cell(to);
                    if (end == cell || !Open(end)) return false;
                }
                if (Text(entity, "kind") == "door" && !rules.Any(rule => Text(rule, "door") == Text(entity, "id")))
                    return false;
            }

            var lanterns = entities.Count(e => Text(e, "kind") == "lantern");
            foreach (var rule in rules)
            {
                var plate = Text(rule, "trigger") == "plate";
                if (!Integer(rule, "seconds", 0, 60) || !Integer(rule, "count", 1, plate ? 1 : Math.Min(lanterns, 9)) ||
                    !Matches("door", Text(rule, "door")) || plate && !Matches("plate", Text(rule, "source"))) return false;
            }
        }
        return true;
    }

    private static bool Fields(JsonElement value, params string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var remaining = fields.ToHashSet(StringComparer.Ordinal);
        return value.EnumerateObject().All(property => remaining.Remove(property.Name)) && remaining.Count == 0;
    }

    private static bool Line(JsonElement value, string name, int max) => Text(value, name) is { } line &&
        line.Length <= max && !line.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029');

    private static bool Id(string id) => id.Length is >= 1 and <= 32 && char.IsAsciiLetterLower(id[0]) &&
        id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    private static bool Reference(JsonElement value, string name) =>
        Text(value, name) is { } id && (id == "" || Id(id));

    private static (int X, int Y) Cell(JsonElement value) =>
        (value.GetProperty("x").GetInt32(), value.GetProperty("y").GetInt32());

    private static bool Point(JsonElement value) => Integer(value, "x", 0, 19) && Integer(value, "y", 0, 9);

    private static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static bool Integer(JsonElement value, string name, long min = -Safe, long max = Safe) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) &&
        field.ValueKind == JsonValueKind.Number && field.TryGetInt64(out var n) && n >= min && n <= max;

    private static bool Array(JsonElement value, string name, int min, int max, Func<JsonElement, bool> valid, bool ids = true)
    {
        if (!value.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array ||
            array.GetArrayLength() < min || array.GetArrayLength() > max) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return array.EnumerateArray().All(item =>
            (!ids || Text(item, "id") is { } id && Id(id) && seen.Add(id)) && valid(item));
    }
}

public sealed record ProjectRevision(Guid Draft, long Releases, string Mode);
public sealed record ProjectSource(JsonElement Content, string[] Files, Guid Revision, Guid? BaseReleaseId,
    string Compiler, string Mode, string InputSha256, string OutputSha256);

public interface IProjectSources
{
    Task<StudioResult<UploadView>> UploadAsync(UploadPackageCommand request, ProjectRevision revision, long maxBytes,
        CancellationToken ct);
    Task<ProjectSource?> FindAsync(Guid gameId, Guid releaseId, CancellationToken ct);
}

public sealed record GetProjectSource(string? Subject, string WorkspaceId, Guid GameId, Guid ReleaseId) : IRequest<ProjectSource?>;

public sealed class GetProjectSourceHandler(DraftAccess access, IProjectSources sources)
    : IRequestHandler<GetProjectSource, ProjectSource?>
{
    public async Task<ProjectSource?> Handle(GetProjectSource request, CancellationToken cancellationToken) =>
        await access.OpenAsync(request.WorkspaceId, request.GameId, request.Subject, cancellationToken)
            is { Kind: PublicationKinds.Game }
            ? await sources.FindAsync(request.GameId, request.ReleaseId, cancellationToken) : null;
}
