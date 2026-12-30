using System.Text.Json;
using System.Text.RegularExpressions;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Works;

/// <summary>Read the current private draft, under the workspace lock for writes. Replacing or
/// discarding a scene, take or whole draft then leaves no stale placement.</summary>
internal static partial class StoryOrigins
{
    internal sealed record Source(Guid Id, string Kind, string Sha256);

    // Pictures can be composited or re-encoded. Library narration takes retain the original bytes.
    private sealed record Placement(Guid VersionId, string Sha256, Guid? TakeId = null)
    {
        public bool Matches(Dictionary<Guid, Source> versions) =>
            versions.TryGetValue(VersionId, out var source) && (TakeId == null
                ? source.Kind is "image" or "graphics"
                : source.Kind == "audio" && source.Sha256 == Sha256);
    }

    [GeneratedRegex(@"\Aart/[a-zA-Z0-9_-]+\.(svg|png|webp|jpg)\z")]
    private static partial Regex PicturePath();

    private static JsonElement Field(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

    // Only explicit sources count. A transcript, caption or unrelated field is never a reference.
    private static List<Placement>? Read(JsonElement content, IEnumerable<string> retained)
    {
        try { return Parse(content, retained); }
        catch (InvalidOperationException) { return null; } // Includes invalid surrogate pairs in a path or digest.
    }

    private static List<Placement>? Parse(JsonElement content, IEnumerable<string> retained)
    {
        var scenes = Field(Field(content, "story"), "scenes");
        List<Placement> result = [];
        if (scenes.ValueKind != JsonValueKind.Array) return result;
        var hashes = retained.ToHashSet(StringComparer.Ordinal);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (Field(content, "files") is { ValueKind: JsonValueKind.Object } map)
            foreach (var file in map.EnumerateObject())
                files[file.Name] = file.Value.ValueKind == JsonValueKind.String ? file.Value.GetString() : null;
        var ids = new HashSet<Guid>();
        foreach (var scene in scenes.EnumerateArray())
        {
            var artwork = Field(scene, "artSources");
            if (artwork.ValueKind != JsonValueKind.Undefined)
            {
                if (artwork.ValueKind != JsonValueKind.Array || artwork.GetArrayLength() > WorkspaceAsset.MaxSources)
                    return null;
                if (artwork.GetArrayLength() > 0)
                {
                    if (Field(scene, "image") is not { ValueKind: JsonValueKind.String } image ||
                        image.GetString() is not { } path || !PicturePath().IsMatch(path) ||
                        !files.TryGetValue(path, out var hash) || hash == null || !hashes.Contains(hash)) return null;
                    var sources = new HashSet<Guid>();
                    foreach (var source in artwork.EnumerateArray())
                    {
                        if (source.ValueKind != JsonValueKind.String || !source.TryGetGuid(out var version) ||
                            version == Guid.Empty) return null;
                        if (sources.Add(version)) result.Add(new(version, hash));
                    }
                }
            }

            var takes = Field(Field(scene, "narration"), "takes");
            if (takes.ValueKind != JsonValueKind.Array) continue;
            foreach (var take in takes.EnumerateArray())
            {
                var source = Field(take, "versionId");
                if (source.ValueKind == JsonValueKind.Undefined) continue;
                if (source.ValueKind != JsonValueKind.String || !source.TryGetGuid(out var version) ||
                    version == Guid.Empty || takes.GetArrayLength() > 100 || ids.Count >= WorkDrafts.MaxFiles ||
                    Field(take, "path") is not { ValueKind: JsonValueKind.String } field ||
                    field.GetString() is not { Length: 46 } path || !path.StartsWith("takes/", StringComparison.Ordinal) ||
                    !path.EndsWith(".bin", StringComparison.Ordinal) || !Guid.TryParseExact(path.AsSpan(6, 36), "D", out var id) ||
                    id == Guid.Empty || !ids.Add(id) || !files.TryGetValue(path, out var hash) || hash == null ||
                    !hashes.Contains(hash)) return null;
                result.Add(new(version, hash, id));
            }
        }
        return result;
    }

    public static async Task<bool> ValidAsync(AyrportDbContext db, string workspace, JsonElement content,
        IReadOnlyList<string> retained, CancellationToken ct)
    {
        var placements = Read(content, retained);
        if (placements == null) return false;
        if (placements.Count == 0) return true;
        var versions = placements.Select(p => p.VersionId).Distinct().ToArray();
        var sources = await db.WorkspaceAssets.Where(a => a.WorkspaceId == workspace &&
            a.ExpiresAt == null && a.Blob.Stored && versions.Contains(a.Id))
            .Select(a => new Source(a.Id, a.Kind, a.Blob.Sha256)).ToDictionaryAsync(a => a.Id, ct);
        return placements.All(p => p.Matches(sources));
    }

    public static async Task<List<(Guid VersionId, AssetTitleUse Use)>> UsesAsync(AyrportDbContext db, string workspace,
        IEnumerable<Source> sources, CancellationToken ct)
    {
        List<(Guid, AssetTitleUse)> uses = [];
        var versions = sources.Where(s => s.Kind is "audio" or "image" or "graphics").ToDictionary(s => s.Id);
        if (versions.Count == 0) return uses;
        var artwork = versions.Values.Any(s => s.Kind != "audio");
        var hashes = versions.Values.Where(s => s.Kind == "audio").Select(s => s.Sha256).Distinct().ToArray();
        var held = db.WorkDraftFiles.Where(f => f.Stored && f.ExpiresAt == null);
        var drafts = from draft in db.WorkDrafts
                     join game in db.Games on draft.GameId equals game.Id
                     where game.WorkspaceId == workspace && game.Kind == PublicationKinds.Story && game.RetiredAt == null &&
                         draft.Bytes <= WorkDrafts.MaxBytes && held.Any(f => f.GameId == game.Id && (artwork || hashes.Contains(f.Sha256)))
                     select new
                     {
                         draft.GameId, draft.Revision, game.Title, draft.Content,
                         Files = held.Where(f => f.GameId == game.Id).OrderBy(f => f.Id).Select(f => new { f.Id, f.Sha256 }).ToArray()
                     };
        await foreach (var draft in drafts.AsAsyncEnumerable().WithCancellation(ct))
        {
            try
            {
                using var json = JsonDocument.Parse(draft.Content);
                var files = draft.Files.ToLookup(f => f.Sha256, f => f.Id);
                if (Read(json.RootElement, files.Select(g => g.Key)) is not { } placements) continue;
                foreach (var placement in placements)
                    if (placement.Matches(versions))
                    {
                        var media = placement.TakeId ?? files[placement.Sha256].First();
                        uses.Add((placement.VersionId, new(draft.GameId, draft.Title, media, true, [], false, draft.Revision)));
                    }
            }
            catch (JsonException) { } // Malformed legacy data must not break unrelated library reads.
        }
        return uses;
    }
}
