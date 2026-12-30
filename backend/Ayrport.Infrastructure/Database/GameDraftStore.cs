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
    Task<ApprovedRemix?> AcceptAsync(GameDraft draft, RemixClaim claim, CancellationToken ct);
}

public sealed record ApprovedRemix(RemixCopy Lineage, string Content);

public sealed class GameDraftStore(AyrportDbContext db, CatalogOptions catalog, TitleReader reader,
    IRemixAdmission? remixes = null) : IGameDraftStore
{
    private static readonly ListOrder<StudioTitle> LastChanged =
        ListOrder<StudioTitle>.ByDescending(x => x.Game.UpdatedAt).ThenBy(x => x.Game.Id);

    private static readonly Expression<Func<StudioTitle, GameDraft>> Draft = x => new GameDraft(x.Game.Id, x.Game.WorkspaceId,
        x.Game.Slug, x.Game.Title, x.Game.Description, x.Game.Audience, x.Game.CreatedAt, x.Game.IsPublished, x.Ready,
        x.Game.Kind, x.Game.Work, x.Game.HiddenAt != null, x.CanReturn, x.Game.Labels, x.Game.CreatorSale, x.Game.CreatorPrice);

    public async Task<DraftCreationResult> CreateWithinLimitAsync(GameDraft draft, int? limit, CreationReceipt? receipt,
        Func<Task<CreationAccess>> recheck,
        CancellationToken cancellationToken = default)
    {
        GameRecord? added = null;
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
                    SELECT "GameId", "Request" FROM "StudioCreations" WHERE "Key" = {receipt.Key}
                    """).SingleOrDefaultAsync(cancellationToken);
                if (prior is not null)
                {
                    if (receipt.Request != prior.Request) return new(DraftCreationDecision.CreateConflict);
                    var existing = await StudioTitle.In(db, draft.WorkspaceId, catalog, reader)
                        .Where(x => x.Game.Id == prior.GameId).Select(Draft).SingleOrDefaultAsync(cancellationToken);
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
                await db.Games.CountAsync(g => g.WorkspaceId == draft.WorkspaceId && g.RetiredAt == null,
                    cancellationToken) >= maximum)
                return new(DraftCreationDecision.QuotaExceeded);
            db.Games.Add(added = new GameRecord
            {
                Id = draft.Id,
                WorkspaceId = draft.WorkspaceId,
                Slug = draft.Slug,
                Title = draft.Title,
                Kind = draft.Kind,
                Work = draft.Work,
                Labels = [.. draft.Labels ?? []],
                Tags = [.. draft.Tags ?? []],
                ContentNotes = draft.ContentNotes,
                Description = draft.Description,
                Audience = draft.Audience,
                IsPublished = false,
                CreatedAt = draft.CreatedAt,
                UpdatedAt = draft.CreatedAt
            });
            if (receipt?.Content is { } content)
                db.WorkDrafts.Add(new WorkDraftRecord
                {
                    GameId = draft.Id, Content = content, Bytes = Encoding.UTF8.GetByteCount(content),
                    Revision = Guid.NewGuid(), UpdatedAt = draft.CreatedAt, ReleaseRevision = 0
                });
            if (copy != null) db.RemixCopies.Add(copy.Lineage);
            await db.SaveChangesAsync(cancellationToken);
            if (receipt is not null)
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO "StudioCreations" ("Key", "Request", "GameId")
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
                foreach (var entry in db.ChangeTracker.Entries<WorkDraftRecord>().Where(x => x.Entity.GameId == draft.Id).ToList())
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

    private sealed record ReceiptRow(Guid GameId, string Request);

    public Task<IReadOnlyList<GameDraft>> ListAsync(string workspaceId, CancellationToken cancellationToken = default) =>
        ReadAsync(StudioTitle.In(db, workspaceId, catalog, reader), 0, int.MaxValue, cancellationToken);

    public async Task<TitlePage> PageAsync(string workspaceId, TitleFilter filter, string? cursor, int? page, int? limit,
        CancellationToken cancellationToken = default)
    {
        var titles = StudioTitle.In(db, workspaceId, catalog, reader);
        if (filter.Kind is { } kind) titles = titles.Where(x => x.Game.Kind == kind);
        if (filter.Audience is { } audience) titles = titles.Where(x => x.Game.Audience == audience);
        if (filter.State is { } state) titles = titles.Where(StudioTitle.Is(state));
        foreach (var pattern in filter.Words.Select(CatalogNames.Containing))
            titles = titles.Where(x => EF.Functions.ILike(x.Game.Title, pattern, "\\") ||
                EF.Functions.ILike(x.Game.Slug, pattern, "\\"));
        var total = await titles.CountAsync(cancellationToken);
        if (page is not { } number)
        {
            var next = await LastChanged.PageAsync(titles, Draft, cursor, limit, cancellationToken);
            return new([.. next.Items.Select(Offered)], next.NextCursor, total);
        }
        var size = Math.Clamp(limit ?? 50, 1, 100);
        return new(await ReadAsync(titles, (number - 1) * size, size, cancellationToken), null, total);
    }

    private async Task<IReadOnlyList<GameDraft>> ReadAsync(IQueryable<StudioTitle> titles, int offset, int limit,
        CancellationToken cancellationToken)
    {
        var drafts = await titles.OrderByDescending(x => x.Game.UpdatedAt).ThenBy(x => x.Game.Id).Skip(offset).Take(limit)
            .Select(Draft).ToListAsync(cancellationToken);
        return [.. drafts.Select(Offered)];
    }

    /// <summary>With the labels that the operator offers now.</summary>
    private GameDraft Offered(GameDraft draft) =>
        draft with { Labels = catalog.Labels.Keep(draft.Kind, draft.Labels ?? []) };
}

/// <summary>A title of a workspace with what its studio says about it.</summary>
internal sealed class StudioTitle
{
    public required GameRecord Game { get; init; }

    /// <summary>Its active release passed the checks.</summary>
    public bool Ready { get; init; }

    /// <inheritdoc cref="GameDraft.CanReturn"/>
    public bool CanReturn { get; init; }

    /// <summary>The workspace's titles of the kinds this instance has. Its limits count those of the other kinds too.</summary>
    public static IQueryable<StudioTitle> In(AyrportDbContext db, string workspaceId, CatalogOptions catalog, TitleReader? reader = null)
    {
        var kinds = catalog.EnabledKinds;
        return (reader?.Titles(db) ?? db.Games).AsNoTracking()
            .Where(g => g.WorkspaceId == workspaceId && g.RetiredAt == null && kinds.Contains(g.Kind))
            .Select(g => new
            {
                Game = g,
                Ready = g.ActiveReleaseId != null && db.GameReleases.Any(r => r.Id == g.ActiveReleaseId &&
                    r.GameId == g.Id && r.IsValidated)
            })
            .Select(x => new StudioTitle
            {
                Game = x.Game,
                Ready = x.Ready,
                CanReturn = x.Ready && !x.Game.IsPublished && x.Game.PublishedAt != null && x.Game.HiddenAt == null &&
                    x.Game.Audience != GameAudience.Private
            });
    }

    public static Expression<Func<StudioTitle, bool>> Is(TitleState state) => state switch
    {
        TitleState.Hidden => x => x.Game.HiddenAt != null,
        TitleState.Published => x => x.Game.HiddenAt == null && x.Game.IsPublished,
        TitleState.Offline => x => x.CanReturn,
        _ => x => x.Game.HiddenAt == null && !x.Game.IsPublished && !x.CanReturn
    };
}
