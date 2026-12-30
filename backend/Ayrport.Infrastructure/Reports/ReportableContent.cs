using System.Security.Cryptography;
using System.Text;
using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Accounts;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Reports;

/// <summary>
/// The configured queue receives a bounded copy and makes decisions about the parent title.
/// A preview is reported and hidden with the title. No draft or executable is needed for that decision.
/// </summary>
public sealed class ReportableContent(AyrportDbContext db, ProfileDirectory people, ICollectionStore collections,
    GameReadService reads, IGameMediaRepository media,
    IGameMediaStorage storage, AppInstance app, TimeProvider clock, IPlayerAdmission? admission = null) : IReportableContent
{
    private const string TitleKind = "title";
    private const string CommentKind = "comment";
    private const string CollectionKind = "collection";

    private const int MaxPictures = 4;

    public async Task<ReportedItem?> CopyAsync(string kind, string id, string reporterSub, CancellationToken ct)
    {
        if (!Guid.TryParseExact(id, "D", out var item)) return null;
        // Private Support lookups do not traverse the browser middleware. Collections can
        // also be public within a private installation, independent of title permissions.
        if (admission != null && !await admission.AdmittedAsync(reporterSub, ct)) return null;
        return kind switch
        {
            TitleKind => await CopyTitleAsync(item, reporterSub, ct),
            CommentKind => await CopyCommentAsync(item, reporterSub, ct),
            CollectionKind => await CopyCollectionAsync(item, reporterSub, ct),
            _ => null
        };
    }

    public async Task SetHiddenAsync(ReportDecision decision, CancellationToken ct)
    {
        DateTimeOffset? hiddenAt = decision.Hidden ? decision.DecidedAt : null;
        if (!Guid.TryParseExact(decision.ItemId, "D", out var id)) return;
        switch (decision.Kind)
        {
            case TitleKind when await db.Games.FindAsync([id], ct) is { } title:
                (title.HiddenAt, title.UpdatedAt) = (hiddenAt, clock.GetUtcNow());
                break;
            case CommentKind when await db.Set<GameComment>().SingleOrDefaultAsync(c => c.Id == id, ct) is { } comment:
                comment.HiddenAt = hiddenAt;
                break;
            case CollectionKind when await db.Set<ExhibitionRecord>().FindAsync([id], ct) is { } collection:
                collection.HiddenAt = hiddenAt;
                break;
        }
    }

    private async Task<ReportedItem?> CopyTitleAsync(Guid id, string reporter, CancellationToken ct)
    {
        if ((await reads.ReadNoticeAsync(id, reporter, ct)).Game is not { } title) return null;
        // Retirement removes the acceptance. Keep only the source references alongside the public credit in the case.
        var row = await db.Games.AsNoTracking().Where(g => g.Id == id && g.RetiredAt == null &&
                g.HiddenAt == null && g.IsPublished && g.Audience == title.Access.Audience)
            .Select(g => new
            {
                g.ActiveReleaseId, g.LiveMetadataRevision,
                Source = db.RemixCopies.Where(c => c.GameId == g.Id)
                    .Select(c => new { c.SourceGameId, c.ReleaseId }).SingleOrDefault()
            }).SingleOrDefaultAsync(ct);
        if (row?.ActiveReleaseId is not { } active) return null;
        var release = await db.GameReleases.AsNoTracking().Where(r => r.Id == active && r.GameId == id && r.IsValidated)
            .Select(r => new { r.Version, r.Notes, r.NativeJson, Artifact = r.ArtifactJson != null }).SingleOrDefaultAsync(ct);
        if (release is null) return null;
        var credit = row.Source is { } source
            ? $"Remix of title {source.SourceGameId}, release {source.ReleaseId}.\nOriginal creator · {title.RemixCredit}"
            : null;
        if (release.Artifact)
        {
            // A report can precede a content notice or purchase. Capture references and live listing metadata
            // only, never the manifest, source, playable files, private images, or pending preview descriptions.
            var approved = (await ArtifactEvidence.ApprovedAsync(db, [active], ct))[active].ToArray();
            if (!await db.Games.AnyAsync(g => g.Id == id && g.ActiveReleaseId == active && g.IsPublished &&
                    g.LiveMetadataRevision == row.LiveMetadataRevision && g.Audience == title.Access.Audience &&
                    g.HiddenAt == null && g.RetiredAt == null, ct)) return null;
            return new ReportedItem(TitleKind, id.ToString(),
                Version([active, row.LiveMetadataRevision, .. approved.Select(s => $"{s.Revision:D}/{s.Digest}")]),
                PageAddresses.Title(app, title.Kind, id, isArtifact: true))
            {
                Author = new ReportedAuthor(WorkspaceId: title.Access.WorkspaceId),
                Title = title.Title,
                Context = credit,
                Text = Lines([
                    ArtifactEvidence.Describe(active, title.Rating.Suitability, approved),
                    title.Rating.Notes, title.Description, title.Controls, string.Join(", ", title.Tags ?? []),
                    title.SupportUrl, release.Version, release.Notes
                ])
            };
        }
        var gamelets = await (from gamelet in db.Gamelets.AsNoTracking()
                              join revision in db.GameletRevisions on gamelet.ActiveRevisionId equals revision.Id
                              where gamelet.GameId == id && gamelet.RetiredAt == null
                              orderby gamelet.Slot
                              select new { revision.Id, revision.Title, revision.Objective }).ToListAsync(ct);
        var edition = NativeEdition.Read(release?.NativeJson);
        // A notice allows a report, but does not authorize copying the edition into Support.
        if (edition is not null && (await reads.ReadAsync(id, reporter, cancellationToken: ct)).Game is null)
            edition = edition.Unbought(title.Binding?.Sale == true);
        return new ReportedItem(TitleKind, id.ToString(),
            Version([row.ActiveReleaseId, row.LiveMetadataRevision, .. gamelets.Select(g => g.Id)]),
            PageAddresses.Title(app, title.Kind, id))
        {
            Author = new ReportedAuthor(WorkspaceId: title.Access.WorkspaceId),
            Title = title.Title,
            Context = credit,
            Text = Lines([
                title.Description, title.Controls, string.Join(", ", title.Tags ?? []),
                title.Work?.Author, title.Rating.Notes, title.SupportUrl,
                title.Work?.Credits, title.Work?.License, title.Work?.Process, edition?.Text ?? edition?.Excerpt, edition?.Lyrics,
                .. edition?.Images.Select(image => Lines([image.AltText, image.Caption])) ?? [],
                .. gamelets.Select(gamelet => Lines([gamelet.Title, gamelet.Objective])),
                release?.Version, release?.Notes
            ]),
            Images = await PicturesAsync(id, edition, ct)
        };
    }

    private async Task<ReportedItem?> CopyCommentAsync(Guid id, string reporter, CancellationToken ct)
    {
        var shown = DiscussionStore.By(db, await people.SeenByAsync(reporter, ct));
        if (await shown.SingleOrDefaultAsync(c => c.Id == id, ct) is not { AuthorSubject: { } author } comment ||
            (await reads.ReadNoticeAsync(comment.GameId, reporter, ct)).Game is not { } title) return null;
        var parent = await shown.Where(c => c.GameId == comment.GameId && c.Id == comment.ReplyToId)
            .Select(c => c.Body).SingleOrDefaultAsync(ct);
        return new ReportedItem(CommentKind, id.ToString(), "1",
            PageAddresses.Title(app, title.Kind, comment.GameId, title.Artifact is not null))
        {
            Author = new ReportedAuthor(Sub: author),
            Text = comment.Body,
            Context = Lines([$"A comment on {title.Title}.", parent is null ? null : $"It answers: {parent}"])
        };
    }

    private async Task<ReportedItem?> CopyCollectionAsync(Guid id, string reporter, CancellationToken ct)
    {
        if (await collections.FindVisibleAsync(id, reporter, ct) is not { } collection) return null;
        var picture = collection.Picture is { } cover && storage.CanRead ? cover : null;
        return new ReportedItem(CollectionKind, id.ToString(), Version([collection.Revision, picture?.Id]), PageAddresses.Collection(app, id))
        {
            Author = new ReportedAuthor(Sub: collection.Owner),
            Title = collection.Title,
            Text = Lines([collection.Introduction, collection.Picture?.AltText, .. collection.Entries.Select(entry => entry.Note)]),
            Images = picture is null ? [] : [await PictureAsync(picture.Id, ct)]
        };
    }

    /// <summary>The pictures its page shows first: an edition's own, or the title's screenshots.</summary>
    private async Task<IReadOnlyList<ReportedImage>> PicturesAsync(Guid id, NativeEdition? edition, CancellationToken ct)
    {
        if (!storage.CanRead) return [];
        IEnumerable<GameMediaItem> shown = edition is null
            ? (await media.ListLiveAsync([id], ct)).GetValueOrDefault(id) ?? []
            : (await media.ListAsync(id, ct)).Where(item => edition.MediaIds.Contains(item.Id))
                .OrderBy(item => Array.IndexOf(edition.MediaIds, item.Id));
        var pictures = new List<ReportedImage>();
        foreach (var item in shown.Where(item => item.Status == GameMediaStatus.Ready &&
                     item.Renditions.Any(r => r.Name == "preview")).Take(MaxPictures))
            pictures.Add(await PictureAsync(item.Id, ct));
        return pictures;
    }

    private async Task<ReportedImage> PictureAsync(Guid id, CancellationToken ct)
    {
        using var content = new MemoryStream();
        await storage.CopyRenditionAsync(id, "preview", content, ct);
        return new ReportedImage("image/webp", content.ToArray());
    }

    private static string Lines(IEnumerable<string?> parts) =>
        string.Join('\n', parts.Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>Changes whenever something that players see does.</summary>
    private static string Version(IEnumerable<object?> parts) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', parts))))[..32];
}
