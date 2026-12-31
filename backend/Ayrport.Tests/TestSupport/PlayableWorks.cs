using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.TestSupport;

/// <summary>Seeds works that players can reach, straight into the database, for tests about who reaches them.</summary>
public static class PlayableWorks
{
    /// <summary>
    /// A work with a validated, active release (one file) in <paramref name="workspaceId"/>, published for
    /// <paramref name="audience"/> unless told otherwise. Returns its id.
    /// </summary>
    public static async Task<Guid> SeedAsync(AyrportDbContext db, string workspaceId, WorkAudience audience,
        bool published = true, string title = "Test game", ContentRating? rating = null,
        ArtifactProfile? profile = null)
    {
        var now = DateTimeOffset.UtcNow;
        var workId = Guid.NewGuid();
        var releaseId = Guid.NewGuid();
        await db.KnowAsync(workspaceId);
        var sha = Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()).PadRight(64, '0');
        db.Works.Add(new WorkRecord
        {
            Id = workId, WorkspaceId = workspaceId, Slug = "game-" + workId.ToString("N"), Title = title,
            Rating = rating ?? ContentRating.Everyone,
            Description = "A test game.", Audience = audience, IsPublished = published, FirstPublishedAt = published ? now : null, ActiveReleaseId = releaseId,
            MetadataRevision = 1, CreatedAt = now, UpdatedAt = now
        });
        db.WorkReleases.Add(new WorkReleaseRecord
        {
            Id = releaseId, WorkId = workId, Sha256 = sha, StorageKey = "releases/" + releaseId.ToString("N"),
            ArtifactJson = (profile ?? new ArtifactProfile("play", ["game"], [], [], [])).ToJson(),
            IsValidated = true, CreatedAt = now, ValidatedAt = now
        });
        db.ReleaseFiles.Add(new ReleaseFileRecord
        {
            ReleaseId = releaseId, Path = "index.html", Bytes = 10, Sha256 = new string('b', 64)
        });
        await db.SaveChangesAsync();
        return workId;
    }

    public static async Task StoreManifestAsync(AyrportDbContext db, string root, Guid releaseId)
    {
        var manifest = await db.WorkReleases.Where(r => r.Id == releaseId).Select(r => r.ArtifactJson).SingleAsync();
        var bytes = Encoding.UTF8.GetBytes(manifest!);
        var folder = Directory.CreateDirectory(Path.Combine(root, "releases", releaseId.ToString("N")));
        await File.WriteAllBytesAsync(Path.Combine(folder.FullName, WorkPackageManifest.FileName), bytes);
        if (await db.ReleaseFiles.AnyAsync(f => f.ReleaseId == releaseId && f.Path == WorkPackageManifest.FileName))
            return;
        db.ReleaseFiles.Add(new ReleaseFileRecord
        {
            ReleaseId = releaseId, Path = WorkPackageManifest.FileName, Bytes = bytes.Length,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes))
        });
        await db.SaveChangesAsync();
    }

    /// <summary>A picture that players see of the title: its cover, without files.</summary>
    public static async Task<Guid> PictureAsync(AyrportDbContext db, Guid work)
    {
        var id = Guid.NewGuid();
        db.WorkMedia.Add(new WorkMediaRecord
        {
            Id = id, WorkId = work, Kind = WorkMediaKind.Screenshot, LiveKind = WorkMediaKind.Screenshot,
            AltText = "A boat", LiveAltText = "A boat", IsLive = true,
            Status = WorkMediaStatus.Ready, SourceFormat = ImageFormat.Png, SourceSha256 = new string('c', 64),
            CreatedBySubject = "curator", CreatedAt = DateTimeOffset.UtcNow
        });
        db.WorkMediaRenditions.Add(new WorkMediaRenditionRecord
        {
            MediaId = id, Name = "w640", Width = 640, Height = 360, Bytes = 100, Sha256 = new string('d', 64)
        });
        await db.SaveChangesAsync();
        return id;
    }

    /// <summary>The caller's Personal workspace id, as the API lists it.</summary>
    public static async Task<string> PersonalAsync(HttpClient client)
    {
        var workspaces = await client.GetFromJsonAsync<JsonElement[]>("/api/workspaces");
        return workspaces!.Single(w => w.GetProperty("kind").GetString() == "Personal").GetProperty("id").GetString()!;
    }
}
