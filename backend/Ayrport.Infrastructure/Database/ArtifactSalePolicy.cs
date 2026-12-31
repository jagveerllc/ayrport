using Ayrport.Application.Delivery;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Check the immutable offering again before activation or sale. Action and categories can only add
/// sample requirements. They never grant a commercial descriptor, tax treatment or approval.
/// </summary>
public static class ArtifactSalePolicy
{
    private const string Review = "Review all previews against this exact version before opening sales.";
    private const string Inventory = "Rebuild the title and its complete preview folders before selling this version.";

    /// <param name="passed">
    /// Keeps for a while which versions passed, for lists that ask about many titles on every read: what is in a version never
    /// changes. What can change is asked each time: whether its files are there, and it and its previews are live.
    /// </param>
    /// <param name="opening">The title becomes public with the change that this check is for, so it needn't be public yet.</param>
    public static async Task<string?> IssueAsync(AyrportDbContext db, IWorkDeliveryConfig delivery, Guid workId,
        Guid releaseId, ArtifactProfile profile, bool live, CancellationToken ct, IMemoryCache? passed = null,
        bool opening = false)
    {
        var release = await (from r in db.WorkReleases.AsNoTracking()
            join g in db.Works on r.WorkId equals g.Id
            where r.WorkId == workId && r.Id == releaseId && r.IsValidated && g.HiddenAt == null &&
                g.RetiredAt == null && (!live || g.ActiveReleaseId == releaseId && g.IsPublished &&
                    (g.Audience == WorkAudience.Public || opening))
            select new { r.Sha256, r.ArtifactJson }).SingleOrDefaultAsync(ct);
        if (release?.ArtifactJson == null || !delivery.Enabled || !delivery.CanServeFiles) return Inventory;

        var key = (typeof(ArtifactSalePolicy), releaseId, release.ArtifactJson);
        if (passed?.Get<Content>(key) is not { } content)
        {
            content = await ReadAsync(db, releaseId, release.Sha256, release.ArtifactJson, profile, delivery, ct);
            if (content.Issue == null) passed?.Set(key, content, TimeSpan.FromMinutes(10));
        }
        if (content.Files.Any(path => !delivery.HasFile(releaseId, path))) return Inventory;
        if (!live || content.Issue != null) return content.Issue;
        var slots = content.Slots;

        // All and only these slots must be live. Neither a stale revision with the same slug nor an
        // unapproved member of a hybrid title can borrow another preview's authorization.
        var approved = await (from s in db.Previews.AsNoTracking()
            join r in db.PreviewRevisions on s.ActiveRevisionId equals r.Id
            where s.WorkId == workId && s.RetiredAt == null && r.PreviewId == s.Id
            select new { s.Slug, r.ReleaseId, r.Sha256 }).ToArrayAsync(ct);
        return approved.Length == slots.Length && slots.All(s => approved.Any(a =>
            a.Slug == s.Slug && a.ReleaseId == releaseId && a.Sha256 == s.Sha256)) ? null : Review;
    }

    private sealed record Content(string? Issue, string[] Files, ReleasePreviewRecord[] Slots);

    private static async Task<Content> ReadAsync(AyrportDbContext db, Guid releaseId, string sha256, string manifest,
        ArtifactProfile profile, IWorkDeliveryConfig delivery, CancellationToken ct)
    {
        var files = await db.ReleaseFiles.AsNoTracking().Where(f => f.ReleaseId == releaseId)
            .Select(f => new ProcessedFile(f.Path, f.Bytes, f.Sha256)).ToArrayAsync(ct);
        var slots = await db.Set<ReleasePreviewRecord>().AsNoTracking().Where(s => s.ReleaseId == releaseId)
            .OrderBy(s => s.Position).ToArrayAsync(ct);
        try
        {
            var stored = ArtifactProfile.Read(manifest);
            if (stored is null || stored.ToJson() != profile.ToJson()) return new(Inventory, [], slots);
            var samples = WorkPackageManifest.ValidateStored(stored, files).Samples.ToArray();
            var verified = new ProcessedPackage("index.html", sha256, files, files.Sum(f => f.Bytes));
            if (samples.Length != slots.Length || samples.Where((d, i) => slots[i].Position != i ||
                d with { Shared = null } != slots[i].Declaration() || slots[i].Sha256 != d.PreviewDigest(releaseId, verified)).Any())
                return new(Review, [], slots);
        }
        catch (PackageRejectedException)
        {
            return new(Inventory, [], slots);
        }

        return new(OfferingIssue(profile, files, delivery.IsEngineFile), [.. files.Select(f => f.Path)], slots);
    }

    /// <summary>Content checks over a previously verified v3 inventory. Semantic review remains mandatory.</summary>
    /// <param name="isEngine">Whether a digest is one of the operator's shared engine files, which are nobody's work to sell.</param>
    public static string? OfferingIssue(ArtifactProfile profile, IReadOnlyList<ProcessedFile> files, Func<string, bool> isEngine)
    {
        bool Tagged(params string[] names) => names.Any(profile.Categories.Contains);
        var poem = Tagged("poem", "poetry");
        var story = Tagged("story", "stories", "book", "fiction") || profile.Action == "read" && !poem;
        var music = Tagged("music", "track", "audio", "song") || profile.Action == "listen";
        var film = Tagged("video", "film", "movie") || profile.Action == "watch";
        var graphics = Tagged("graphic", "graphics", "gallery", "image", "illustration") || profile.Action == "view";
        var full = files.Where(f => !f.Path.StartsWith("previews/", StringComparison.Ordinal) && f.Bytes > 0).ToArray();
        if (!full.Any(f => f.Path == WorkPackageManifest.EntryPoint)) return Inventory;
        // What each preview gives away: its own folder and the files it shares.
        var samples = new PackageDeclarations(profile).Samples.ToDictionary(d => d.Slug,
            d => d.Files(files).Where(f => f.Bytes > 0).ToArray(), StringComparer.Ordinal);
        var previews = profile.Previews;
        if (samples.Any(s => !s.Value.Any(f => f.Path == $"previews/{s.Key}/index.html")) || files.Any(f =>
                f.Path.Split('/') is ["previews", var slug, ..] && !samples.ContainsKey(slug))) return Inventory;
        if (samples.Values.Select(slot => string.Join(",", slot.Select(f => f.Sha256).Order(StringComparer.Ordinal)))
                .Distinct(StringComparer.Ordinal).Count() != samples.Count)
            return "Each preview needs its own distinct content.";

        var excerpts = previews.Where(p => p.Mode == "continue").ToArray();
        if (story && excerpts.Length == 0) return "Include a free story excerpt with a continuation.";
        if (excerpts.Length > 0 && !profile.Routes.Except(excerpts.Select(p => p.RouteId)).Any())
            return "Reserve at least one section outside all the free excerpts.";

        // A separate clip is required, not just a seek offset into the master. File sizes cannot
        // establish true duration. The reviewer must check the actual render and its full duration.
        bool Clip(Func<ProcessedFile, bool> media) => full.Any(media) && previews.Any(p =>
            p.Mode == "clip" && p.DurationSeconds is >= 5 and <= 30 && samples[p.Slug].Any(media));
        if (music && !Clip(Audio)) return "Include a separate 5–30 second audio clip and a full recording.";
        if (film && !Clip(Video)) return "Include a separate 5–30 second video clip and the full film.";

        string? cover = null;
        if (graphics)
        {
            var images = full.Where(Image).OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
            var first = images.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f.Path) == "cover") ?? images.FirstOrDefault();
            var view = previews.FirstOrDefault(p => p.Mode == "view");
            if (first == null || view == null || !images.Any(f => f.Sha256 != first.Sha256) ||
                !samples[view.Slug].Any(f => Image(f) && f.Sha256 == first.Sha256))
                return "Keep the first graphic free in a view preview and add a different image for buyers.";
            cover = first.Sha256;
        }

        // A script or Wasm module may contain the entire work. A second engine file is
        // not evidence that a module is safe to share. Detect renamed copies by digest.
        var exposed = samples.SelectMany(s => s.Value).Select(f => f.Sha256).ToHashSet(StringComparer.Ordinal);
        foreach (var file in full)
        {
            if (!exposed.Contains(file.Sha256) || Image(file) && file.Sha256 == cover) continue;
            if (isEngine(file.Sha256) || SdkFiles.Contains(file.Sha256) || Extension(file) is ".css" or ".woff" or ".woff2" or ".ttf" or ".otf") continue;
            return "A preview includes an entire protected file. Replace that copy with a separate excerpt.";
        }
        return null;
    }

    private static string Extension(ProcessedFile file) => Path.GetExtension(file.Path).ToLowerInvariant();
    private static bool Image(ProcessedFile file) =>
        Extension(file) is ".jpg" or ".jpeg" or ".png" or ".gif" or ".avif" or ".webp" or ".svg";
    private static bool Audio(ProcessedFile file) =>
        Extension(file) is ".wav" or ".ogg" or ".m4a" or ".opus" or ".aac" or ".mp3" or ".flac";
    private static bool Video(ProcessedFile file) => Extension(file) is ".mp4" or ".webm" or ".mov" or ".m4v";
}
