using Ayrport.Application.Access;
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

    /// <param name="versions">Titles, each with the version that is asked about. A whole page takes as many questions as one title.</param>
    /// <param name="known">
    /// Keeps for a while what was found in a version, for lists and files that ask on every read: what is in one never changes.
    /// What can change is asked each time: whether its files are there, and whether it is live.
    /// </param>
    /// <param name="opening">The title becomes public with the change that this check is for, so it needn't be public yet.</param>
    /// <returns>What is wrong with each version; null for one that can be sold.</returns>
    public static async Task<IReadOnlyDictionary<Guid, string?>> IssuesAsync(AyrportDbContext db, IWorkDeliveryConfig delivery,
        IReadOnlyCollection<(Guid Work, Guid Release)> versions, bool live, CancellationToken ct, IMemoryCache? known = null,
        bool opening = false)
    {
        var issues = versions.ToDictionary(v => v.Release, _ => (string?)Missing);
        if (issues.Count == 0 || !delivery.Enabled || !delivery.CanServeFiles) return issues;
        Guid[] asked = [.. issues.Keys];
        var there = await (from r in db.WorkReleases
            join g in db.Works on r.WorkId equals g.Id
            where asked.Contains(r.Id) && r.IsValidated && g.HiddenAt == null &&
                g.RetiredAt == null && (!live || g.ActiveReleaseId == r.Id && g.IsPublished &&
                    (g.Audience == WorkAudience.Public || opening))
            select new { r.WorkId, r.Id }).ToListAsync(ct);
        foreach (var (release, found) in await ReadAsync(db, delivery,
                     [.. there.Where(r => versions.Contains((r.WorkId, r.Id))).Select(r => r.Id)], known, ct))
            issues[release] = found.Issue ?? (found.Files.All(name => delivery.HasFile(release, name)) ? null : Missing);
        return issues;
    }

    /// <summary>
    /// Which of these versions have previews that everybody may open before they buy the title: none of them gives away a part of what
    /// is sold. An editor can put another version live, and a session can be from before the title had a price.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> WithFreePreviewsAsync(AyrportDbContext db, IWorkDeliveryConfig delivery,
        IReadOnlyCollection<Guid> versions, IMemoryCache known, CancellationToken ct) =>
        (await ReadAsync(db, delivery, versions, known, ct)).Where(v => v.Value.Issue is null).Select(v => v.Key).ToHashSet();

    private sealed record Found(string? Issue, string[] Files);

    private static async Task<Dictionary<Guid, Found>> ReadAsync(AyrportDbContext db, IWorkDeliveryConfig delivery,
        IReadOnlyCollection<Guid> versions, IMemoryCache? known, CancellationToken ct)
    {
        static object Key(Guid release) => (typeof(SalePolicy), release);
        var found = new Dictionary<Guid, Found>();
        foreach (var version in versions)
            if (known?.Get<Found>(Key(version)) is { } kept) found[version] = kept;
        Guid[] unread = [.. versions.Where(version => !found.ContainsKey(version)).Distinct()];
        if (unread.Length == 0) return found;
        var files = (await db.ReleaseFiles.AsNoTracking().Where(f => unread.Contains(f.ReleaseId))
            .Select(f => new { f.ReleaseId, File = new ReleaseFile(f.Path, f.Bytes, f.Sha256, f.Type, f.IsOpen) }).ToListAsync(ct))
            .ToLookup(f => f.ReleaseId, f => f.File);
        foreach (var version in await db.WorkReleases.AsNoTracking().Where(r => unread.Contains(r.Id) && r.IsValidated).ToListAsync(ct))
        {
            if (version.Contents is not { } contents) continue;
            var issue = contents.CommercialType() is { } type
                ? OfferingIssue(contents, type, [.. files[version.Id]], delivery.EngineFiles) : ITitleBindings.ClassificationIssue;
            found[version.Id] = new(issue, [.. files[version.Id].Select(f => f.Path)]);
            known?.Set(Key(version.Id), found[version.Id], TimeSpan.FromMinutes(10));
        }
        return found;
    }

    /// <summary>What to change in the file before it can be sold. A person still has to look at what the previews show.</summary>
    /// <param name="type">What it is sold as: one of <see cref="CommercialTypes"/>.</param>
    /// <param name="engines">The digests of the operator's shared engine files, which are nobody's work to sell.</param>
    public static string? OfferingIssue(WorkContents work, string type, IReadOnlyList<ReleaseFile> files, IReadOnlyCollection<string> engines)
    {
        // What anybody gets: the pages of the previews with what they load.
        var byPath = files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        if (work.Previews.Any(p => p.Files is null))
            return "Say in “files” of every preview what it loads. Until somebody buys the title, a preview gets nothing else.";
        var free = work.Previews.ToDictionary(p => p.Id, p => p.Files!.Select(byPath.GetValueOrDefault).OfType<ReleaseFile>().ToArray());

        // The previews have folders of their own, so that their files can be told from those that are sold.
        var folders = work.Previews.Select(p => Folder(WorkContents.Page(p.Entry))).ToHashSet(StringComparer.Ordinal);
        if (folders.Contains("") ||
            work.Chapters.Select(c => c.Entry).Append(work.Entry).Any(entry => folders.Contains(Folder(WorkContents.Page(entry)))))
            return "Put the page of each preview and what it loads into a folder of its own, such as “previews/first-level/”.";
        var cover = byPath.GetValueOrDefault(work.Cover.File)?.Sha256;
        bool Shared(ReleaseFile file) => file.Sha256 == cover || file.IsOpen || engines.Contains(file.Sha256) ||
            file.Type == "text/css" || file.Type.StartsWith("font/", StringComparison.Ordinal);
        if (free.Values.SelectMany(own => own).FirstOrDefault(f => !folders.Contains(Folder(f.Path)) && !Shared(f)) is { } outside)
            return $"A preview loads “{outside.Path}”, which is a part of what you sell. Give it an excerpt of its own, or name the license in “files” if everybody may pass the file on.";
        var sold = files.Where(f => !folders.Contains(Folder(f.Path))).ToArray();

        var excerpts = work.Previews.Where(p => p is { Mode: WorkPreview.Excerpt, ContinueAt: not null }).ToArray();
        if (type == CommercialTypes.Story && excerpts.Length == 0) return "Add an excerpt that says in “continueAt” with which chapter the story goes on.";
        if (excerpts.Length > 0 && !work.Chapters.Select(c => c.Id).Except(excerpts.Select(p => p.ContinueAt)).Any())
            return "Keep at least one chapter that no excerpt leads to.";

        // A cut of its own, not a place in the whole recording. A person has to check how long it really is.
        if (type == CommercialTypes.Track && !(sold.Any(f => Of(f, "audio/")) && work.Previews.Any(p =>
                p is { Mode: WorkPreview.Excerpt, Seconds: >= 5 and <= 30 } && free[p.Id].Any(f => Of(f, "audio/")))))
            return "Add an excerpt of 5 to 30 seconds with an audio file of its own, beside the whole recording.";

        // Copies under another name are found by their content.
        var given = free.Values.SelectMany(own => own).Select(f => f.Sha256).ToHashSet(StringComparer.Ordinal);
        var copies = sold.Where(f => given.Contains(f.Sha256) && !Shared(f)).DistinctBy(f => f.Sha256).ToArray();
        if (type == CommercialTypes.Image)
        {
            if (!work.Previews.Any(p => p.Mode == WorkPreview.Excerpt && free[p.Id].Any(f => Of(f, "image/"))) ||
                !sold.Any(f => Of(f, "image/") && !given.Contains(f.Sha256) && f.Sha256 != cover))
                return "Show one of the pictures in an excerpt, and keep others for those who buy the title.";
            // One picture of several can be seen whole.
            if (copies is [var one] && Of(one, "image/")) copies = [];
        }
        return copies is [var copy, ..]
            ? $"A preview has all of “{copy.Path}”, which is a part of what you sell. Give it an excerpt instead, or name the license in “files” if everybody may pass the file on." : null;
    }

    private static bool Of(ReleaseFile file, string type) => file.Type.StartsWith(type, StringComparison.Ordinal);

    /// <summary>The first folder of a path. Empty for a file that is in none.</summary>
    private static string Folder(string path) => path.IndexOf('/') is >= 0 and var end ? path[..end] : "";
}
