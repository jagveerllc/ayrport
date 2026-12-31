using Microsoft.EntityFrameworkCore;
using Npgsql;
using Ayrport.Application.Delivery;
using Ayrport.Application.WorkServices;
using Ayrport.Domain.Access;
using Ayrport.Application.Publishing;

namespace Ayrport.Infrastructure.Database;

public sealed class PreviewLaunchStore(AyrportDbContext db, IWorkAchievementStore achievements) : IPreviewLaunchStore
{
    /// <summary>Godot's data file, which the app may fetch before its card is on screen.</summary>
    private const string Package = "index.pck";

    // A release switch immediately hides removed or changed challenges without erasing progression.
    // The feed filters by the same rule before drawing a shuffle round.
    private IQueryable<PreviewRevisionRecord> Eligible(bool challenge = false) =>
        from r in db.PreviewRevisions.AsNoTracking()
        join t in db.Previews on r.PreviewId equals t.Id
        join g in db.Works on t.WorkId equals g.Id
        join b in db.WorkReleases on g.ActiveReleaseId equals b.Id
        where b.WorkId == g.Id && b.IsValidated && db.Set<ReleasePreviewRecord>().Any(d =>
            d.ReleaseId == b.Id && d.Slug == t.Slug && d.Sha256 == r.Sha256 &&
            b.ArtifactJson != null && r.ReleaseId == b.Id &&
            d.Mode != null && (!challenge || d.Mode == "challenge"))
        select r;

    // The exact revision must still belong to the requested preview, even for a Studio preview.
    private async Task<PreviewEntry?> VisibleAsync(Guid workId, Guid? previewId, Guid revisionId, bool preview,
        string? keyWorkspace, CancellationToken ct)
    {
        var found = await (
            from r in Eligible()
            join t in db.Previews on r.PreviewId equals t.Id
            join g in db.Works on t.WorkId equals g.Id
            join b in db.WorkReleases on g.ActiveReleaseId equals b.Id
            join d in db.Set<ReleasePreviewRecord>() on new { ReleaseId = b.Id, t.Slug } equals new { d.ReleaseId, d.Slug }
            where (previewId == null || t.Id == previewId) && t.WorkId == workId && t.RetiredAt == null &&
                  r.Id == revisionId && g.RetiredAt == null && g.HiddenAt == null &&
                  (keyWorkspace == null || g.WorkspaceId == keyWorkspace) &&
                  (preview || t.ActiveRevisionId == r.Id && g.IsPublished && g.Audience == WorkAudience.Public)
            select new
            {
                t.Slug, ReleaseId = b.Id, b.ArtifactJson, d.Mode, d.RouteId,
                Packages = db.ReleaseFiles.Where(f => f.ReleaseId == b.Id &&
                    (f.Path == Package || f.Path == "previews/" + t.Slug + "/" + Package)).ToList()
            }).SingleOrDefaultAsync(ct);
        if (found is null) return null;
        // The approved digest covers the shared files, so the immutable manifest may say here which they are.
        var shared = ArtifactProfile.Read(found.ArtifactJson)!.Previews.Single(p => p.Slug == found.Slug).Shared ?? [];
        var entry = new PreviewEntry(found.Slug, found.ReleaseId, null, found.Mode!, found.RouteId, shared);
        return entry with { PackageBytes = found.Packages.Find(f => f.Path == entry.PathOf(Package))?.Bytes };
    }

    public Task<PreviewEntry?> ResolveAsync(PreviewAttempt attempt, string? keyWorkspace, CancellationToken ct) =>
        VisibleAsync(attempt.WorkId, attempt.PreviewId, attempt.RevisionId, attempt.Preview, keyWorkspace, ct);

    // The same visibility check runs at Continue and at ticket redemption. A revision has exactly
    // one parent slot. Resolve its declared slug from the server, never from a URL or a message.
    public async Task<string?> ContinuationAsync(Guid workId, Guid releaseId, Guid? previewId, Guid revisionId,
        bool preview, CancellationToken ct)
    {
        var entry = await VisibleAsync(workId, previewId, revisionId, preview, null, ct);
        return entry is { Mode: "continue" } && entry.ReleaseId == releaseId ? entry.RouteId : null;
    }

    public async Task<bool> AddAsync(PreviewAttempt attempt, string ticketHash, CancellationToken ct)
    {
        db.PreviewLaunches.Add(new PreviewLaunchRecord
        {
            Id = attempt.Id, Subject = attempt.Subject, WorkId = attempt.WorkId, PreviewId = attempt.PreviewId,
            RevisionId = attempt.RevisionId, Preview = attempt.Preview, IssuedAt = attempt.IssuedAt,
            ExpiresAt = attempt.ExpiresAt, TicketHash = ticketHash, ReleaseId = attempt.ReleaseId,
            ApprovedNotice = attempt.ApprovedNotice
        });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            // The publisher withdrew this revision while access was being checked.
            return false;
        }
        return true;
    }

    public Task<PreviewAttempt?> FindAsync(Guid launchId, string hash, bool ticket, DateTimeOffset now, CancellationToken ct)
    {
        var earliest = now - LaunchTokens.TicketLifetime;
        var rows = db.PreviewLaunches.AsNoTracking().Where(l => l.Id == launchId && l.ExpiresAt > now);
        rows = ticket
            ? rows.Where(l => l.TicketHash == hash && l.RedeemedAt == null && l.IssuedAt > earliest)
            : rows.Where(l => l.SessionHash == hash && l.RedeemedAt != null);
        return rows.Select(l => new PreviewAttempt(l.Id, l.WorkId, l.PreviewId, l.RevisionId,
            l.Subject, l.Preview, l.IssuedAt, l.ExpiresAt, l.ReleaseId, l.ApprovedNotice)).SingleOrDefaultAsync(ct);
    }

    public async Task<bool> RedeemAsync(Guid launchId, string sessionHash, DateTimeOffset now, CancellationToken ct)
    {
        var earliest = now - LaunchTokens.TicketLifetime;
        return await db.PreviewLaunches.Where(l => l.Id == launchId && l.RedeemedAt == null &&
                l.IssuedAt > earliest && l.ExpiresAt > now)
            .ExecuteUpdateAsync(q => q.SetProperty(l => l.SessionHash, sessionHash)
                .SetProperty(l => l.RedeemedAt, now), ct) == 1;
    }

    public async Task<bool> ServedAsync(Guid id, DateTimeOffset now, CancellationToken ct) =>
        await db.PreviewLaunches.Where(l => l.Id == id && l.RedeemedAt != null && l.ExpiresAt > now)
            .ExecuteUpdateAsync(q => q.SetProperty(l => l.ServedAt, l => l.ServedAt ?? now), ct) == 1;

    public async Task MarkWorkServedAsync(Guid launchId, DateTimeOffset now, CancellationToken ct) =>
        await db.WorkLaunches.Where(l => l.Id == launchId && !l.Preview && l.Subject != null &&
            l.RedeemedAt != null && l.SessionExpiresAt > now && l.ServedAt == null)
            .ExecuteUpdateAsync(q => q.SetProperty(l => l.ServedAt, now), ct);

    public async Task<PreviewProgress> ProgressAsync(Guid workId, string subject, CancellationToken ct)
    {
        var eligible = Eligible(challenge: true);
        var cards = await db.Previews.AsNoTracking()
            .Where(t => t.WorkId == workId && t.RetiredAt == null && eligible.Any(r => r.Id == t.ActiveRevisionId))
            .OrderBy(t => t.Slot)
            .Select(t => new { t.Id, Won = db.PreviewCompletions.Any(c => c.PreviewId == t.Id && c.Subject == subject) })
            .ToListAsync(ct);
        return new(workId, cards.Where(t => t.Won).Select(t => t.Id).ToArray(), cards.Count);
    }

    public async Task<PreviewWin?> WinAsync(Guid workId, Guid previewId, Guid launchId, string subject,
        DateTimeOffset now, CancellationToken ct)
    {
        var attempt = await db.PreviewLaunches.AsNoTracking().SingleOrDefaultAsync(l => l.Id == launchId &&
            l.WorkId == workId && l.PreviewId == previewId && l.Subject == subject && !l.Preview &&
            l.ServedAt != null && l.ExpiresAt > now, ct);
        if (attempt == null) return null;
        return await CompleteAsync(workId, previewId, attempt.RevisionId, attempt.ReleaseId,
            launchId, subject, now, ct);
    }

    public async Task<PreviewWin?> WinInWorkAsync(Guid workId, string slug, Guid launchId, string subject,
        DateTimeOffset now, CancellationToken ct)
    {
        // Only a regular session that received the entire index can report a menu victory.
        // The player supplies a slug, never a release, revision, achievement or account ID.
        var delivered = await (
            from l in db.WorkLaunches.AsNoTracking()
            join t in db.Previews on l.WorkId equals t.WorkId
            where l.Id == launchId && l.WorkId == workId && l.Subject == subject && !l.Preview &&
                  l.SessionHash != null && l.RedeemedAt != null && l.ServedAt != null && l.SessionExpiresAt > now &&
                  t.Slug == slug && t.RetiredAt == null && t.ActiveRevisionId != null
            select new { l.ReleaseId, t.Id, t.ActiveRevisionId }).SingleOrDefaultAsync(ct);
        if (delivered?.ActiveRevisionId is not { } revisionId) return null;
        return await CompleteAsync(workId, delivered.Id, revisionId, delivered.ReleaseId,
            null, subject, now, ct);
    }

    private async Task<PreviewWin?> CompleteAsync(Guid workId, Guid previewId, Guid revisionId, Guid releaseId,
        Guid? exploreLaunchId, string subject, DateTimeOffset now, CancellationToken ct)
    {
        // Publication and preview replacement take locks in this order. Re-read the active revision
        // and the parent's definitions inside the same transaction as the one-time reward.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var work = await db.Works.FromSqlInterpolated(
                $"SELECT *, xmin FROM \"Works\" WHERE \"Id\" = {workId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (work is not { IsPublished: true, Audience: WorkAudience.Public, RetiredAt: null, HiddenAt: null, ActiveReleaseId: not null }) return null;
        var card = await db.Previews.FromSqlInterpolated(
                $"SELECT * FROM \"Previews\" WHERE \"Id\" = {previewId} FOR SHARE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (card == null || card.WorkId != workId || card.ActiveRevisionId != revisionId ||
            card.RetiredAt != null) return null;
        var revision = await Eligible(challenge: true)
            .SingleOrDefaultAsync(r => r.Id == revisionId && r.PreviewId == previewId, ct);
        if (revision == null || releaseId != work.ActiveReleaseId) return null;

        if (exploreLaunchId is { } launchId &&
            await db.PreviewLaunches.Where(l => l.Id == launchId && l.Subject == subject && l.ExpiresAt > now)
                .ExecuteUpdateAsync(q => q.SetProperty(l => l.CompletedAt, l => l.CompletedAt ?? now), ct) != 1)
            return null;
        var added = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "PreviewCompletions" ("WorkId","PreviewId","Subject","RevisionId","CompletedAt")
            VALUES ({workId},{previewId},{subject},{revisionId},{now})
            ON CONFLICT ("Subject","PreviewId") DO NOTHING
            """, ct);
        string? award = null;
        if (added == 1 && revision.AchievementId is { } id &&
            WorkAchievements.Parse(work.LiveAchievementsJson).Any(a => a.Id == id))
        {
            var unlock = await achievements.UnlockAsync(workId, false, subject, id, now, ct);
            if (unlock.Newly) award = id;
        }
        await transaction.CommitAsync(ct);
        return new(workId, previewId, true, added == 1, award);
    }
}
