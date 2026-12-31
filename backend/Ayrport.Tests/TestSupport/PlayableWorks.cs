using System.Net.Http.Json;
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
    /// A work with a validated, active version (one file) in <paramref name="workspaceId"/>, published for
    /// <paramref name="audience"/> unless told otherwise. Returns its id.
    /// </summary>
    /// <param name="change">What the version says about itself that others don't.</param>
    public static async Task<Guid> SeedAsync(AyrportDbContext db, string workspaceId, WorkAudience audience,
        bool published = true, string title = "Test game", ContentRating? rating = null, Func<WorkContents, WorkContents>? change = null)
    {
        var now = DateTimeOffset.UtcNow;
        await db.KnowAsync(workspaceId);
        var says = TestVersions.Says(title) with { Content = rating ?? new(ContentRating.ForEveryone, []) };
        var work = TestVersions.Work(workspaceId, title);
        (work.Audience, work.IsPublished, work.FirstPublishedAt) = (audience, published, published ? now : null);
        await AddVersionAsync(db, work, change?.Invoke(says) ?? says);
        return work.Id;
    }

    /// <summary>Adds the work with this active version, one file and the version's previews.</summary>
    public static async Task<WorkReleaseRecord> AddVersionAsync(AyrportDbContext db, WorkRecord work, WorkContents says)
    {
        var release = TestVersions.Release(work.Id, says);
        work.Describe(release);
        (work.ActiveReleaseId, work.MetadataRevision) = (release.Id, 1);
        db.Works.Add(work);
        db.WorkReleases.Add(release);
        db.ReleaseFiles.Add(TestVersions.File(release.Id));
        TestVersions.ShowPreviews(db, release);
        await db.SaveChangesAsync();
        return release;
    }

    /// <summary>The picture that players see of the title, its cover, without files.</summary>
    public static async Task<Guid> PictureAsync(AyrportDbContext db, Guid work)
    {
        var id = Guid.NewGuid();
        var cover = await db.Works.Where(w => w.Id == work).Select(w => w.CoverSha256).SingleAsync();
        db.WorkMedia.Add(new WorkMediaRecord
        {
            Id = id, WorkId = work, Kind = WorkMediaKind.Cover, AltText = "",
            Status = WorkMediaStatus.Ready, SourceFormat = ImageFormat.Png, SourceSha256 = cover!,
            CreatedBySubject = "curator", CreatedAt = DateTimeOffset.UtcNow
        });
        db.WorkMediaRenditions.Add(new WorkMediaRenditionRecord
        {
            MediaId = id, Name = "preview", Width = 960, Height = 540, Bytes = 100, Sha256 = new string('d', 64)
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
