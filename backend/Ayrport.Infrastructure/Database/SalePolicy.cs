using Ayrport.Application.Delivery;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Whether a version can be sold without its previews giving the rest away. What it says that it is can only ask for more
/// samples. It never decides what the title may be sold as: a reviewer in Accounts does.
/// </summary>
public static class SalePolicy
{
    private const string Missing = "The files of this version aren't there. Upload it again.";

    /// <param name="passed">
    /// Keeps for a while which versions passed, for lists that ask about many titles on every read: what is in a version never
    /// changes. What can change is asked each time: whether its files are there, and whether it is live.
    /// </param>
    /// <param name="opening">The title becomes public with the change that this check is for, so it needn't be public yet.</param>
    public static async Task<string?> IssueAsync(AyrportDbContext db, IWorkDeliveryConfig delivery, Guid workId,
        Guid releaseId, bool live, CancellationToken ct, IMemoryCache? passed = null, bool opening = false)
    {
        var there = await (from r in db.WorkReleases
            join g in db.Works on r.WorkId equals g.Id
            where r.WorkId == workId && r.Id == releaseId && r.IsValidated && g.HiddenAt == null &&
                g.RetiredAt == null && (!live || g.ActiveReleaseId == releaseId && g.IsPublished &&
                    (g.Audience == WorkAudience.Public || opening))
            select r.Id).AnyAsync(ct);
        if (!there || !delivery.Enabled || !delivery.CanServeFiles) return Missing;

        var key = (typeof(SalePolicy), releaseId);
        if (passed?.Get<string[]>(key) is not { } paths)
        {
            var version = await db.WorkReleases.AsNoTracking().SingleAsync(r => r.Id == releaseId, ct);
            var files = await db.ReleaseFiles.AsNoTracking().Where(f => f.ReleaseId == releaseId)
                .Select(f => new ReleaseFile(f.Path, f.Bytes, f.Sha256, f.Type, f.IsOpen)).ToArrayAsync(ct);
            if (version.Contents is not { } contents) return Missing;
            if (OfferingIssue(contents, files, delivery.EngineFiles) is { } issue) return issue;
            paths = [.. files.Select(f => f.Path)];
            passed?.Set(key, paths, TimeSpan.FromMinutes(10));
        }
        return paths.All(path => delivery.HasFile(releaseId, path)) ? null : Missing;
    }

    /// <summary>What to change in the file before it can be sold. A person still has to look at what the previews show.</summary>
    /// <param name="engines">The digests of the operator's shared engine files, which are nobody's work to sell.</param>
    public static string? OfferingIssue(WorkContents work, IReadOnlyList<ReleaseFile> files, IReadOnlyCollection<string> engines)
    {
        bool Is(params string[] names) => (work.Categories ?? []).Any(category => names.Contains(category.ToLowerInvariant()));
        var poem = Is("poem", "poetry");
        var story = Is("story", "stories", "book", "fiction") || work.Action == "read" && !poem;
        var music = Is("music", "track", "audio", "song") || work.Action == "listen";
        var film = Is("video", "film", "movie") || work.Action == "watch";
        var graphics = Is("graphic", "graphics", "gallery", "image", "illustration") || work.Action == "view";

        // What anybody gets: the pages of the previews with what they load.
        var byPath = files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        if (work.Previews.Any(p => p.Files is null))
            return "Say in “files” of every preview what it loads. Until somebody buys the title, a preview gets nothing else.";
        var free = work.Previews.ToDictionary(p => p.Id, p => p.Files!.Select(byPath.GetValueOrDefault).OfType<ReleaseFile>().ToArray());

        // The previews have folders of their own, so that their files can be told from those that are sold.
        var folders = work.Previews.Select(p => Folder(Page(p.Entry))).ToHashSet(StringComparer.Ordinal);
        if (work.Chapters.Select(c => c.Entry).Append(work.Entry).Any(entry => folders.Contains(Folder(Page(entry)))) || folders.Contains(""))
            return "Put the page of each preview and what it loads into a folder of its own, such as “previews/first-level/”.";
        var cover = byPath.GetValueOrDefault(work.Cover.File)?.Sha256;
        bool Shared(ReleaseFile file) => file.Sha256 == cover || file.IsOpen || engines.Contains(file.Sha256) ||
            file.Type == "text/css" || file.Type.StartsWith("font/", StringComparison.Ordinal);
        if (free.Values.SelectMany(own => own).FirstOrDefault(f => !folders.Contains(Folder(f.Path)) && !Shared(f)) is { } outside)
            return $"A preview loads “{outside.Path}”, which is a part of what you sell. Give it an excerpt of its own.";
        var sold = files.Where(f => !folders.Contains(Folder(f.Path))).ToArray();

        var excerpts = work.Previews.Where(p => p is { Mode: WorkPreview.Excerpt, ContinueAt: not null }).ToArray();
        if (story && excerpts.Length == 0) return "Add an excerpt that says in “continueAt” with which chapter the story goes on.";
        if (excerpts.Length > 0 && !work.Chapters.Select(c => c.Id).Except(excerpts.Select(p => p.ContinueAt)).Any())
            return "Keep at least one chapter that no excerpt leads to.";

        // A cut of its own, not a place in the whole recording. A person has to check how long it really is.
        bool Cut(string type) => sold.Any(f => Of(f, type)) && work.Previews.Any(p =>
            p is { Mode: WorkPreview.Excerpt, Seconds: >= 5 and <= 30 } && free[p.Id].Any(f => Of(f, type)));
        if (music && !Cut("audio/")) return "Add an excerpt of 5 to 30 seconds with an audio file of its own, beside the whole recording.";
        if (film && !Cut("video/")) return "Add an excerpt of 5 to 30 seconds with a video file of its own, beside the whole film.";

        // Copies under another name are found by their content.
        var given = free.Values.SelectMany(own => own).Select(f => f.Sha256).ToHashSet(StringComparer.Ordinal);
        var copies = sold.Where(f => given.Contains(f.Sha256) && !Shared(f)).DistinctBy(f => f.Sha256).ToArray();
        if (graphics)
        {
            if (!work.Previews.Any(p => p.Mode == WorkPreview.Excerpt && free[p.Id].Any(f => Of(f, "image/"))) ||
                !sold.Any(f => Of(f, "image/") && !given.Contains(f.Sha256) && f.Sha256 != cover))
                return "Show one of the pictures in an excerpt, and keep others for those who buy the title.";
            // One picture of several can be seen whole.
            if (copies is [var one] && Of(one, "image/")) copies = [];
        }
        return copies is [var copy, ..]
            ? $"A preview has all of “{copy.Path}”, which is a part of what you sell. Give it an excerpt instead." : null;
    }

    private static bool Of(ReleaseFile file, string type) => file.Type.StartsWith(type, StringComparison.Ordinal);

    /// <summary>The file that an address inside a work opens.</summary>
    private static string Page(string entry) => entry.Split('?', '#')[0];

    /// <summary>The first folder of a path. Empty for a file that is in none.</summary>
    private static string Folder(string path) => path.IndexOf('/') is >= 0 and var end ? path[..end] : "";
}
