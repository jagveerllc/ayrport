using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Tests.TestSupport;

/// <summary>Versions of works and what they say about themselves, for tests that need no file.</summary>
public static class TestVersions
{
    /// <summary>What a small game says. The cover's text is "A boat".</summary>
    public static WorkContents Says(string title = "Test game", string version = "1.0.0", Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(), Version = version, Title = title, Description = "A test game.", Language = "en",
        Creators = [new("Mara Example")], Cover = new("cover.png", "A boat"), Entry = "index.html", Action = "play", Categories = ["game"],
        Content = new(ContentRating.ForEveryone, []),
        Accessibility = new(["none"], ["none"], ["unknown"])
    };

    /// <summary>Makes it another kind of work, by what people do with it and its category.</summary>
    public static Func<WorkContents, WorkContents> Kind(string action, params string[] categories) =>
        says => says with { Action = action, Categories = categories };

    /// <summary>A challenge that loads its own folder only, as a title for sale needs.</summary>
    public static WorkPreview Challenge(string id = "five", string title = "Five", int seconds = 10) =>
        new(id, WorkPreview.Challenge, title, seconds, $"{id}/index.html", "Tap five stars", Files: [$"{id}/index.html"]);

    public static WorkPreview Excerpt(string id = "sample", string title = "Sample", int seconds = 15) =>
        new(id, WorkPreview.Excerpt, title, seconds, $"{id}/index.html", Files: [$"{id}/index.html"]);

    public static string Json(WorkContents says) => JsonSerializer.Serialize(says, WorkContents.Json);

    /// <summary>A private title without a version.</summary>
    public static WorkRecord Work(string workspaceId, string title = "Test game", Guid? id = null)
    {
        var now = DateTimeOffset.UtcNow;
        var workId = id ?? Guid.NewGuid();
        return new WorkRecord
        {
            Id = workId, WorkspaceId = workspaceId, Slug = "game-" + workId.ToString("N"), Title = title, Description = "A test game.",
            CreatedAt = now, UpdatedAt = now
        };
    }

    /// <summary>A checked version that says this.</summary>
    public static WorkReleaseRecord Release(Guid workId, WorkContents? says = null, Guid? id = null, DateTimeOffset? at = null)
    {
        var releaseId = id ?? Guid.NewGuid();
        says ??= Says();
        return new WorkReleaseRecord
        {
            Id = releaseId, WorkId = workId, Version = says.Version, Fingerprint = Sha256($"{releaseId} content"), Sha256 = Sha256($"{releaseId} file"),
            CoverSha256 = Sha256($"{workId} cover"), ContentsJson = Json(says), StorageKey = "releases/" + releaseId.ToString("N"),
            PackageBytes = 100, IsValidated = true, CreatedAt = at ?? DateTimeOffset.UtcNow
        };
    }

    public static ReleaseFileRecord File(Guid releaseId, string path = "index.html", string type = "text/html", long bytes = 10,
        string? sha256 = null) => new() { ReleaseId = releaseId, Path = path, Type = type, Bytes = bytes, Sha256 = sha256 ?? new string('b', 64) };

    /// <summary>The records of its previews, which an activation makes.</summary>
    public static IReadOnlyList<PreviewRecord> ShowPreviews(AyrportDbContext db, WorkReleaseRecord release)
    {
        var shown = release.Contents!.Previews.Select(preview => new PreviewRecord
        {
            Id = Guid.NewGuid(), WorkId = release.WorkId, Name = preview.Id, ReleaseId = release.Id, Mode = preview.Mode,
            NamesFiles = preview.Files is not null
        }).ToList();
        db.Previews.AddRange(shown);
        return shown;
    }

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
