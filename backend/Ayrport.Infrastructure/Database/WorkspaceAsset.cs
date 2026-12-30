using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>One private object per workspace and digest. Its row charges quota from reservation to physical deletion.</summary>
public sealed class WorkspaceBlob
{
    public Guid Id { get; set; }
    public required string WorkspaceId { get; set; }
    public required string Sha256 { get; set; }
    public long Bytes { get; set; }
    public bool Stored { get; set; }
}

/// <summary>Private provenance of a title-local copy. No release or player response contains source ids.</summary>
public sealed class MediaAssetOrigin
{
    public Guid MediaId { get; set; }
    public Guid VersionId { get; set; }

    private sealed record DraftSelection(Guid GameId, string? Ids, string? Audio);

    // Only the selected media ids count. A caption or unrelated field can also contain an id as plain text.
    internal static async Task<HashSet<(Guid Game, Guid Media, bool Audio)>> DraftsAsync(AyrportDbContext db, Guid[] games,
        CancellationToken ct)
    {
        HashSet<(Guid, Guid, bool)> selected = [];
        if (games.Length == 0) return selected;
        var drafts = await db.Database.SqlQuery<DraftSelection>($"""
            SELECT "GameId", ("Content"::json -> 'edition' -> 'mediaIds')::text AS "Ids",
                "Content"::json -> 'edition' ->> 'audioId' AS "Audio"
            FROM "WorkDrafts" WHERE "GameId" = ANY({games})
            """).ToListAsync(ct);
        foreach (var draft in drafts)
        {
            if (Guid.TryParseExact(draft.Audio, "D", out var master)) selected.Add((draft.GameId, master, true));
            if (draft.Ids == null) continue;
            using var document = JsonDocument.Parse(draft.Ids);
            if (document.RootElement.ValueKind != JsonValueKind.Array) continue;
            foreach (var item in document.RootElement.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.TryGetGuid(out var id))
                    selected.Add((draft.GameId, id, false));
        }
        return selected;
    }
}

/// <summary>A checked master references the exact workspace versions used to make it.</summary>
public sealed class AudioAssetOrigin
{
    public Guid AudioId { get; set; }
    public Guid VersionId { get; set; }
}

/// <summary>Only an upload reservation expires. A completed version pins the blob and its source versions indefinitely.</summary>
public sealed class WorkspaceAsset
{
    public Guid Id { get; set; }
    public required string WorkspaceId { get; set; }
    public Guid AssetId { get; set; }
    public int Version { get; set; }
    public required string Name { get; set; }
    public required string Rights { get; set; }
    public string[] Tags { get; set; } = [];
    public required string Kind { get; set; }
    public required string ContentType { get; set; }
    public Guid[] Dependencies { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public Guid BlobId { get; set; }
    public WorkspaceBlob Blob { get; set; } = null!;

    internal const int MaxSources = 256;

    // Check exact immutable versions under the same quota lock used to delete a library history.
    internal static async Task<bool> SourcesAvailableAsync(AyrportDbContext db, string workspace, Guid[] sources,
        string originalKind, string projectKind, CancellationToken ct) =>
        sources.Length == 0 || sources.Length <= MaxSources &&
            await db.WorkspaceAssets.CountAsync(a => a.WorkspaceId == workspace && a.ExpiresAt == null && a.Blob.Stored &&
                (a.Kind == originalKind || a.Kind == projectKind) && sources.Contains(a.Id), ct) == sources.Length;

    internal static void Configure(ModelBuilder model)
    {
        model.Entity<MediaAssetOrigin>(b =>
        {
            b.ToTable("MediaAssetOrigins");
            b.HasKey(x => new { x.MediaId, x.VersionId });
            b.HasOne<GameMediaRecord>().WithMany().HasForeignKey(x => x.MediaId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<WorkspaceAsset>().WithMany().HasForeignKey(x => x.VersionId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<AudioAssetOrigin>(b =>
        {
            b.ToTable("AudioAssetOrigins");
            b.HasKey(x => new { x.AudioId, x.VersionId });
            b.HasOne<AudioAsset>().WithMany().HasForeignKey(x => x.AudioId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<WorkspaceAsset>().WithMany().HasForeignKey(x => x.VersionId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WorkspaceBlob>(b =>
        {
            b.ToTable("WorkspaceBlobs");
            b.HasKey(x => new { x.WorkspaceId, x.Id });
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.WorkspaceId).HasMaxLength(64);
            b.Property(x => x.Sha256).HasMaxLength(64);
            b.HasIndex(x => new { x.WorkspaceId, x.Sha256 }).IsUnique();
        });
        model.Entity<WorkspaceAsset>(b =>
        {
            b.ToTable("WorkspaceAssets");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.WorkspaceId).HasMaxLength(64);
            b.Property(x => x.Name).HasMaxLength(160);
            b.Property(x => x.Rights).HasMaxLength(1000);
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.ContentType).HasMaxLength(64);
            b.HasOne(x => x.Blob).WithMany().HasForeignKey(x => new { x.WorkspaceId, x.BlobId })
                .OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.ExpiresAt).HasFilter("\"ExpiresAt\" IS NOT NULL");
            b.HasIndex(x => new { x.WorkspaceId, x.AssetId, x.Version }).IsUnique()
                .HasFilter("\"ExpiresAt\" IS NULL");
        });
    }
}
