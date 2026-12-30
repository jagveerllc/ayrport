using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Works;

/// <summary>Story takes stay in the private draft. Read its current revision directly, under the
/// workspace lock for writes, so a replaced or discarded take leaves no stale placement.</summary>
internal static class NarrationOrigins
{
    private sealed record Take(Guid VersionId, Guid Id, string Sha256);

    private static JsonElement Field(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

    // Only library takes declare a version. A transcript, caption or unrelated field is never a reference.
    private static List<Take>? Read(JsonElement content, IEnumerable<string> retained)
    {
        try { return Parse(content, retained); }
        catch (InvalidOperationException) { return null; } // Includes invalid surrogate pairs in a path or digest.
    }

    private static List<Take>? Parse(JsonElement content, IEnumerable<string> retained)
    {
        var scenes = Field(Field(content, "story"), "scenes");
        List<Take> result = [];
        if (scenes.ValueKind != JsonValueKind.Array) return result;
        var hashes = retained.ToHashSet(StringComparer.Ordinal);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (Field(content, "files") is { ValueKind: JsonValueKind.Object } map)
            foreach (var file in map.EnumerateObject())
                files[file.Name] = file.Value.ValueKind == JsonValueKind.String ? file.Value.GetString() : null;
        var ids = new HashSet<Guid>();
        foreach (var scene in scenes.EnumerateArray())
        {
            var takes = Field(Field(scene, "narration"), "takes");
            if (takes.ValueKind != JsonValueKind.Array) continue;
            foreach (var take in takes.EnumerateArray())
            {
                var source = Field(take, "versionId");
                if (source.ValueKind == JsonValueKind.Undefined) continue;
                if (source.ValueKind != JsonValueKind.String || !source.TryGetGuid(out var version) ||
                    version == Guid.Empty || takes.GetArrayLength() > 100 || result.Count >= WorkDrafts.MaxFiles ||
                    Field(take, "path") is not { ValueKind: JsonValueKind.String } field ||
                    field.GetString() is not { Length: 46 } path || !path.StartsWith("takes/", StringComparison.Ordinal) ||
                    !path.EndsWith(".bin", StringComparison.Ordinal) || !Guid.TryParseExact(path.AsSpan(6, 36), "D", out var id) ||
                    id == Guid.Empty || !ids.Add(id) || !files.TryGetValue(path, out var hash) || hash == null ||
                    !hashes.Contains(hash)) return null;
                result.Add(new(version, id, hash));
            }
        }
        return result;
    }

    public static async Task<bool> ValidAsync(AyrportDbContext db, string workspace, JsonElement content,
        IReadOnlyList<string> retained, CancellationToken ct)
    {
        var takes = Read(content, retained);
        if (takes == null) return false;
        if (takes.Count == 0) return true;
        var versions = takes.Select(t => t.VersionId).Distinct().ToArray();
        var sources = await db.WorkspaceAssets.Where(a => a.WorkspaceId == workspace && a.Kind == "audio" &&
            a.ExpiresAt == null && a.Blob.Stored && versions.Contains(a.Id))
            .Select(a => new { a.Id, a.Blob.Sha256 }).ToDictionaryAsync(a => a.Id, a => a.Sha256, ct);
        return takes.All(t => sources.TryGetValue(t.VersionId, out var hash) && hash == t.Sha256);
    }

    public static async Task<List<(Guid VersionId, AssetTitleUse Use)>> UsesAsync(AyrportDbContext db, string workspace,
        Dictionary<Guid, string> versions, CancellationToken ct)
    {
        List<(Guid, AssetTitleUse)> uses = [];
        if (versions.Count == 0) return uses;
        var hashes = versions.Values.Distinct().ToArray();
        var held = db.WorkDraftFiles.Where(f => f.Stored && f.ExpiresAt == null);
        var drafts = from draft in db.WorkDrafts
                     join game in db.Games on draft.GameId equals game.Id
                     where game.WorkspaceId == workspace && game.Kind == PublicationKinds.Story && game.RetiredAt == null &&
                         draft.Bytes <= WorkDrafts.MaxBytes && held.Any(f => f.GameId == game.Id && hashes.Contains(f.Sha256))
                     select new
                     {
                         draft.GameId, draft.Revision, game.Title, draft.Content,
                         Files = held.Where(f => f.GameId == game.Id).Select(f => f.Sha256).ToArray()
                     };
        await foreach (var draft in drafts.AsAsyncEnumerable().WithCancellation(ct))
        {
            try
            {
                using var json = JsonDocument.Parse(draft.Content);
                if (Read(json.RootElement, draft.Files) is not { } takes) continue;
                foreach (var take in takes)
                    if (versions.TryGetValue(take.VersionId, out var hash) && hash == take.Sha256)
                        uses.Add((take.VersionId, new(draft.GameId, draft.Title, take.Id, true, [], false, draft.Revision)));
            }
            catch (JsonException) { } // Malformed legacy data must not break unrelated library reads.
        }
        return uses;
    }
}
