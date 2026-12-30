using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Tests.TestSupport;

/// <summary>Seeds games that players can reach, straight into the database, for tests about who reaches them.</summary>
public static class PlayableGames
{
    /// <summary>
    /// A game with a validated, active release (one file) in <paramref name="workspaceId"/>, published for
    /// <paramref name="audience"/> unless told otherwise. Returns its id.
    /// </summary>
    public static async Task<Guid> SeedAsync(AyrportDbContext db, string workspaceId, GameAudience audience,
        bool published = true, string title = "Test game", WorkMetadata? story = null,
        ContentRating? rating = null)
    {
        var now = DateTimeOffset.UtcNow;
        var gameId = Guid.NewGuid();
        var releaseId = Guid.NewGuid();
        await db.KnowAsync(workspaceId);
        var sha = Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()).PadRight(64, '0');
        db.Games.Add(new GameRecord
        {
            Id = gameId, WorkspaceId = workspaceId, Slug = "game-" + gameId.ToString("N"), Title = title,
            Kind = story == null ? "game" : "story", Work = story, Rating = rating ?? ContentRating.Everyone,
            Description = "A test game.", Audience = audience, IsPublished = published, FirstPublishedAt = published ? now : null, ActiveReleaseId = releaseId,
            MetadataRevision = 1, CreatedAt = now, UpdatedAt = now
        });
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = releaseId, GameId = gameId, Sha256 = sha, StorageKey = "releases/" + releaseId.ToString("N"),
            ArtifactJson = story == null ? Ayrport.Application.Works.ArtifactOutput.DefaultManifest : null,
            IsValidated = true, CreatedAt = now, ValidatedAt = now
        });
        db.ReleaseFiles.Add(new ReleaseFileRecord
        {
            ReleaseId = releaseId, Path = "index.html", Bytes = 10, Sha256 = new string('b', 64)
        });
        await db.SaveChangesAsync();
        return gameId;
    }

    /// <summary>A published poem in <paramref name="workspaceId"/>. Returns its id.</summary>
    public static Task<Guid> PoemAsync(AyrportDbContext db, string workspaceId, GameAudience audience, string title,
        EditionInput input, params string[] labels) =>
        WorkAsync(db, workspaceId, audience, "poem", title, NativeEdition.Create(input, []), labels);

    /// <summary>A published poem, graphic or track in <paramref name="workspaceId"/>. Returns its id.</summary>
    public static async Task<Guid> WorkAsync(AyrportDbContext db, string workspaceId, GameAudience audience, string kind,
        string title, NativeEdition edition, params string[] labels)
    {
        await db.KnowAsync(workspaceId);
        var (id, release) = (Guid.NewGuid(), Guid.NewGuid());
        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        var work = new GameRecord
        {
            Id = id, WorkspaceId = workspaceId, Slug = $"{kind}-{id:N}", Kind = kind, Title = title,
            Description = "Evening", IsPublished = true, FirstPublishedAt = at, Audience = audience, ActiveReleaseId = release, CreatedAt = at,
            UpdatedAt = at, Labels = labels, Work = WorkMetadata.Of(kind, "A")
        };
        work.GoLive();
        db.Games.Add(work);
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = release, GameId = id, Sha256 = new string('a', 64), StorageKey = $"native/{release:N}",
            NativeJson = edition.Serialize(), IsValidated = true, CreatedAt = at, ValidatedAt = at
        });
        await db.SaveChangesAsync();
        return id;
    }

    /// <summary>A picture that players see of the title: its cover, without files.</summary>
    public static async Task<Guid> PictureAsync(AyrportDbContext db, Guid game)
    {
        var id = Guid.NewGuid();
        db.GameMedia.Add(new GameMediaRecord
        {
            Id = id, GameId = game, Kind = GameMediaKind.Screenshot, LiveKind = GameMediaKind.Screenshot,
            AltText = "A boat", LiveAltText = "A boat", IsLive = true,
            Status = GameMediaStatus.Ready, SourceFormat = ImageFormat.Png, SourceSha256 = new string('c', 64),
            CreatedBySubject = "curator", CreatedAt = DateTimeOffset.UtcNow
        });
        db.GameMediaRenditions.Add(new GameMediaRenditionRecord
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
