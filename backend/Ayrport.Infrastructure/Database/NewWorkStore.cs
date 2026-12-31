using System.Data;
using System.Text;
using System.Linq.Expressions;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Jagveer.Platform.Runtime.Database;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ayrport.Infrastructure.Database;

/// <summary>Called only inside title creation after acquiring the destination workspace quota lock.</summary>
public interface IRemixAdmission
{
    Task<ApprovedRemix?> AcceptAsync(NewWork draft, RemixClaim claim, CancellationToken ct);
}

public sealed record ApprovedRemix(RemixCopy Lineage, string Content);

public sealed class NewWorkStore(AyrportDbContext db, CatalogOptions catalog, TitleReader reader,
    IRemixAdmission? remixes = null) : INewWorkStore
{
    private static readonly ListOrder<StudioTitle> LastChanged =
        ListOrder<StudioTitle>.ByDescending(x => x.Work.UpdatedAt).ThenBy(x => x.Work.Id);

    private static readonly Expression<Func<StudioTitle, NewWork>> Draft = x => new NewWork(x.Work.Id, x.Work.WorkspaceId,
        x.Work.Slug, x.Work.Title, x.Work.Description, x.Work.Audience, x.Work.CreatedAt, x.Work.IsPublished, x.HasVersion,
        x.Work.HiddenAt != null, x.CanReturn, x.Work.Labels, x.Work.CreatorSale, x.Work.CreatorPrice, x.Work.Language);

    public async Task<DraftCreationResult> CreateWithinLimitAsync(NewWork draft, int? limit, CreationReceipt? receipt,
        Func<Task<CreationAccess>> recheck,
        CancellationToken cancellationToken = default)
    {
        WorkRecord? added = null;
        ApprovedRemix? copy = null;
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted, cancellationToken);
            await WorkspaceQuotaLock.AcquireAsync(db, draft.WorkspaceId, cancellationToken);
            // Access and the remaining quota can change while the title waits its turn.
            var access = await recheck();
            if (access.Decision != DraftCreationDecision.Created) return new(access.Decision);
            limit = access.Titles;
            if (receipt is not null)
            {
                var prior = await db.Database.SqlQuery<ReceiptRow>($"""
                    SELECT "WorkId", "Request" FROM "StudioCreations" WHERE "Key" = {receipt.Key}
                    """).SingleOrDefaultAsync(cancellationToken);
                if (prior is not null)
                {
                    if (receipt.Request != prior.Request) return new(DraftCreationDecision.CreateConflict);
                    var existing = await StudioTitle.In(db, draft.WorkspaceId, reader)
                        .Where(x => x.Work.Id == prior.WorkId).Select(Draft).SingleOrDefaultAsync(cancellationToken);
                    return existing is null ? new(DraftCreationDecision.NotFound)
                        : new(DraftCreationDecision.Created, Offered(existing));
                }
                if (receipt.Remix is { } claim)
                {
                    if (remixes == null) return new(DraftCreationDecision.NotFound);
                    copy = await remixes.AcceptAsync(draft, claim, cancellationToken);
                    if (copy == null) return new(DraftCreationDecision.NotFound);
                    receipt = receipt with { Content = copy.Content };
                    // Resolving the grant may have waited on withdrawal, repricing or a release change.
                    access = await recheck();
                    if (access.Decision != DraftCreationDecision.Created) return new(access.Decision);
                    limit = access.Titles;
                }
                if (receipt.Content is { } text && !await RetainedStorage.FitsAsync(db, draft.WorkspaceId,
                        Encoding.UTF8.GetByteCount(text), access.StorageMb, cancellationToken))
                    return new(DraftCreationDecision.StorageFull);
            }
            if (limit is { } maximum &&
                await db.Works.CountAsync(g => g.WorkspaceId == draft.WorkspaceId && g.RetiredAt == null,
                    cancellationToken) >= maximum)
                return new(DraftCreationDecision.QuotaExceeded);
            if (await db.Works.AnyAsync(g => g.WorkspaceId == draft.WorkspaceId && g.Slug == draft.Slug, cancellationToken))
                return new(DraftCreationDecision.SlugConflict);
            db.Works.Add(added = new WorkRecord
            {
                Id = draft.Id,
                WorkspaceId = draft.WorkspaceId,
                Slug = draft.Slug,
                Title = draft.Title,
                Labels = [.. draft.Labels ?? []],
                Description = draft.Description,
                Audience = draft.Audience,
                IsPublished = false,
                CreatedAt = draft.CreatedAt,
                UpdatedAt = draft.CreatedAt
            });
            if (receipt?.Content is { } content)
                db.WorkDrafts.Add(new WorkDraftRecord
                {
                    WorkId = draft.Id, Content = content, Bytes = Encoding.UTF8.GetByteCount(content),
                    Revision = Guid.NewGuid(), UpdatedAt = draft.CreatedAt, ReleaseRevision = 0
                });
            if (copy != null) db.RemixCopies.Add(copy.Lineage);
            await db.SaveChangesAsync(cancellationToken);
            if (receipt is not null)
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO "StudioCreations" ("Key", "Request", "WorkId")
                    VALUES ({receipt.Key}, {receipt.Request}, {draft.Id})
                    """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(DraftCreationDecision.Created, draft);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: "23505" })
        {
            // Left in the context, it would be saved again with the next name that the caller tries, and refused with it.
            db.Entry(added!).State = EntityState.Detached;
            if (copy != null) db.Entry(copy.Lineage).State = EntityState.Detached;
            if (receipt?.Content is not null)
                foreach (var entry in db.ChangeTracker.Entries<WorkDraftRecord>().Where(x => x.Entity.WorkId == draft.Id).ToList())
                    entry.State = EntityState.Detached;
            if (error.InnerException is PostgresException { ConstraintName: "IX_RemixCopies_Recipient_RequestId" })
                return new(DraftCreationDecision.CreateConflict);
            return new(DraftCreationDecision.SlugConflict);
        }
        catch (Exception error) when (error is PostgresException { SqlState: "40001" } ||
            error is DbUpdateException { InnerException: PostgresException { SqlState: "40001" } })
        {
            return new(DraftCreationDecision.CreateConflict);
        }
    }

    private sealed record ReceiptRow(Guid WorkId, string Request);

    public Task<IReadOnlyList<NewWork>> ListAsync(string workspaceId, CancellationToken cancellationToken = default) =>
        ReadAsync(StudioTitle.In(db, workspaceId, reader), 0, int.MaxValue, cancellationToken);

    public async Task<TitlePage> PageAsync(string workspaceId, TitleFilter filter, string? cursor, int? page, int? limit,
        CancellationToken cancellationToken = default)
    {
        var titles = StudioTitle.In(db, workspaceId, reader);
        if (filter.Audience is { } audience) titles = titles.Where(x => x.Work.Audience == audience);
        if (filter.State is { } state) titles = titles.Where(StudioTitle.Is(state));
        foreach (var word in filter.Words)
        {
            var pattern = CatalogNames.Containing(word);
            Guid? id = Guid.TryParseExact(word, "D", out var given) ? given : null;
            titles = titles.Where(x => EF.Functions.ILike(x.Work.Title, pattern, "\\") ||
                EF.Functions.ILike(x.Work.Slug, pattern, "\\") || id != null && x.Work.FileId == id);
        }
        var total = await titles.CountAsync(cancellationToken);
        if (page is not { } number)
        {
            var next = await LastChanged.PageAsync(titles, Draft, cursor, limit, cancellationToken);
            return new([.. next.Items.Select(Offered)], next.NextCursor, total);
        }
        var size = Math.Clamp(limit ?? 50, 1, 100);
        return new(await ReadAsync(titles, (number - 1) * size, size, cancellationToken), null, total);
    }

    private async Task<IReadOnlyList<NewWork>> ReadAsync(IQueryable<StudioTitle> titles, int offset, int limit,
        CancellationToken cancellationToken)
    {
        var drafts = await titles.OrderByDescending(x => x.Work.UpdatedAt).ThenBy(x => x.Work.Id).Skip(offset).Take(limit)
            .Select(Draft).ToListAsync(cancellationToken);
        return [.. drafts.Select(Offered)];
    }

    /// <summary>With the labels that the operator offers now.</summary>
    private NewWork Offered(NewWork draft) =>
        draft with { Labels = catalog.Labels.Keep(draft.Labels ?? []) };
}

/// <summary>A title of a workspace with what its studio says about it.</summary>
internal sealed class StudioTitle
{
    public required WorkRecord Work { get; init; }

    /// <inheritdoc cref="NewWork"/>
    public bool HasVersion { get; init; }

    /// <inheritdoc cref="NewWork"/>
    public bool CanReturn { get; init; }

    /// <summary>The workspace's titles.</summary>
    public static IQueryable<StudioTitle> In(AyrportDbContext db, string workspaceId, TitleReader? reader = null)
    {
        return (reader?.Titles(db) ?? db.Works).AsNoTracking()
            .Where(g => g.WorkspaceId == workspaceId && g.RetiredAt == null)
            .Select(g => new
            {
                Work = g,
                HasVersion = db.WorkReleases.Any(r => r.WorkId == g.Id && r.IsValidated),
                Ready = db.WorkReleases.Any(r => r.Id == g.ActiveReleaseId && r.WorkId == g.Id && r.IsValidated)
            })
            .Select(x => new StudioTitle
            {
                Work = x.Work,
                HasVersion = x.HasVersion,
                CanReturn = x.Ready && !x.Work.IsPublished && x.Work.PublishedAt != null && x.Work.HiddenAt == null &&
                    x.Work.Audience != WorkAudience.Private
            });
    }

    public static Expression<Func<StudioTitle, bool>> Is(TitleState state) => state switch
    {
        TitleState.Hidden => x => x.Work.HiddenAt != null,
        TitleState.Published => x => x.Work.HiddenAt == null && x.Work.IsPublished,
        TitleState.Offline => x => x.CanReturn,
        _ => x => x.Work.HiddenAt == null && !x.Work.IsPublished && !x.CanReturn
    };
}
