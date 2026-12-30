using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Application.Common;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Accounts;
using MediatR;

namespace Ayrport.Application.Access;

/// <summary>Only live metadata is eligible for a selection. An existing selection can always be withdrawn.</summary>
public sealed record SelectionCandidate(GameSnapshot Game, string Title, string Kind, WorkMetadata? Work,
    string Suitability, bool Featured, string Revision, Guid? ArtifactRelease = null)
{
    public string? Evidence { get; init; }
}

public sealed record SelectionReceipt(string Fingerprint, string Revision);

public sealed record RetiredTitle(Guid Id, DateTimeOffset At)
{
    public string Cursor => string.Create(CultureInfo.InvariantCulture, $"{At.UtcTicks}.{Id:N}");

    public static RetiredTitle? Parse(string? value) =>
        value is { Length: <= 52 } && value.Split('.') is [var at, var id] &&
        long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) &&
        ticks <= DateTimeOffset.MaxValue.UtcTicks && Guid.TryParseExact(id, "N", out var title)
            ? new(title, new DateTimeOffset(ticks, TimeSpan.Zero)) : null;
}

public interface IAdministrationReceipts
{
    /// <summary>Serializes retries across replicas and resources before checking their outcome.</summary>
    Task<SelectionReceipt?> LockRequestAsync(Guid requestId, CancellationToken ct);
    void Record(Guid requestId, string fingerprint, string revision);
}

public sealed record RelatedTitle(Guid GameId, Guid SourceGameId, Guid ReleaseId, string Credit, bool Held);

public interface ITitleSelections
{
    Task<IReadOnlyList<SelectionCandidate>> ListAsync(Guid? after, string query, bool? featured, int take, CancellationToken ct);
    Task<IReadOnlyList<RetiredTitle>> RetiredAsync(string product, Guid? title, RetiredTitle? after, int take, CancellationToken ct);
    Task<IReadOnlyList<RelatedTitle>> RelatedAsync(Guid title, Guid? after, int take, CancellationToken ct);
    Task<SelectionCandidate?> LockTitleAsync(Guid id, CancellationToken ct);
    Task<string> ApplyAsync(Guid id, bool featured, CancellationToken ct);
}

/// <summary>
/// Use the catalog's access and publication rules for both the list and the final decision, even when an operator
/// can separately review hidden titles. Check the live gallery in the same way as direct selection.
/// </summary>
public sealed class SelectionEligibility(InstanceConfiguration instance, IWorkspaceEntitlements rights, IMakers makers,
    IGameMediaRepository media, CatalogOptions catalog, StoryOptions stories, TimeProvider clock)
{
    public async Task<IReadOnlyDictionary<Guid, string>> EligibleAsync(
        IReadOnlyList<SelectionCandidate> candidates, string subject, CancellationToken ct)
    {
        var found = new Dictionary<Guid, string>();
        if (!instance.Enabled("discovery") || !instance.Enabled("delivery")) return found;
        var published = candidates.Where(c =>
            c.Game is { Audience: GameAudience.Public, IsPublished: true, IsHidden: false, HasValidatedRelease: true } &&
            c.Suitability == ContentRating.General && catalog.Discoverable(c.Kind, stories) &&
            c.Kind is PublicationKinds.Game or PublicationKinds.Story && PublicationKinds.Valid(c.Kind, c.Work)).ToList();
        if (published.Count == 0) return found;
        var workspaces = published.Select(c => c.Game.WorkspaceId).Distinct().ToArray();
        var state = await rights.GetManyAsync(workspaces, ct);
        var seen = await makers.FindAsync(workspaces, subject, ct);
        var pictures = await media.ListLiveAsync(published.Select(c => c.Game.Id).ToArray(), ct);
        foreach (var candidate in published)
        {
            var game = candidate.Game;
            if (seen.GetValueOrDefault(game.WorkspaceId) is not { ForEveryone: true } maker ||
                GameAccess.CanPlay(game, state.GetValueOrDefault(game.WorkspaceId),
                    new PlayerContext(subject, null, null, SeesMaker: true), clock.GetUtcNow()) != AccessDecision.Allowed ||
                !HasPicture(pictures[game.Id])) continue;
            found[game.Id] = maker.Profile.Name ?? "@" + maker.Profile.Handle;
        }
        return found;
    }

    internal static bool HasPicture(IReadOnlyList<GameMediaItem> pictures) =>
        GameMediaViews.Game(pictures, (_, _) => "", isPublic: true).Gallery.Count > 0;
}

public sealed record SelectionItem(Guid Id, string Revision, IReadOnlyDictionary<string, string> Values, string[] Actions);

public sealed record ListSelectionsQuery(string Subject, string? Query, string? Cursor, string? View = null) : IRequest<ListPage<SelectionItem>?>;

public sealed class ListSelectionsQueryValidator : AbstractValidator<ListSelectionsQuery>
{
    public ListSelectionsQueryValidator()
    {
        RuleFor(x => x.Query).MaximumLength(100).Must(q => q == null || !q.Any(char.IsControl));
        RuleFor(x => x.Cursor).Must((x, c) => c == null || (x.View == "retired"
            ? RetiredTitle.Parse(c) != null : c.Length == 32 && Guid.TryParseExact(c, "N", out _)));
        RuleFor(x => x.View).Must(v => v is null or "featured" or "available" or "retired" or "remixes");
    }
}

public sealed class ListSelectionsQueryHandler(AdministrationAccess administration, ITitleSelections store, AppInstance app,
    SelectionEligibility eligibility) : IRequestHandler<ListSelectionsQuery, ListPage<SelectionItem>?>
{
    private const int PageSize = 25;

    public async Task<ListPage<SelectionItem>?> Handle(ListSelectionsQuery request, CancellationToken cancellationToken)
    {
        if (!await administration.AdmitsAsync(request.Subject, "titles.read", cancellationToken)) return null;
        var query = request.Query?.Trim() ?? "";
        if (request.View == "retired")
            return await RetiredAsync(query, RetiredTitle.Parse(request.Cursor), cancellationToken);
        Guid? after = request.Cursor is { } cursor ? Guid.ParseExact(cursor, "N") : null;
        if (request.View == "remixes")
            return await RelatedAsync(query, after, cancellationToken);
        bool? featured = request.View is { } view ? view == "featured" : null;
        var items = new List<SelectionItem>();
        // Bound the work even when many publishers are offline. Resume after the last examined row.
        for (var batch = 0; batch < 4; batch++)
        {
            var candidates = await store.ListAsync(after, query, featured, PageSize + 1, cancellationToken);
            var page = candidates.Take(PageSize).ToList();
            var eligible = await eligibility.EligibleAsync(page, request.Subject, cancellationToken);
            foreach (var row in page)
            {
                after = row.Game.Id;
                var available = eligible.TryGetValue(row.Game.Id, out var maker);
                if (!available && (!row.Featured || query.Length > 0)) continue;
                items.Add(new(row.Game.Id, row.Revision, new Dictionary<string, string>
                {
                    ["title"] = available ? row.Title : "Unavailable title",
                    ["maker"] = maker ?? "",
                    ["status"] = (row.Featured ? "Featured" : "Available") +
                        (available && row.Evidence != null ? " · " + row.Evidence : ""),
                    ["retiredAt"] = ""
                }, [row.Featured ? "unfeature" : "feature"]));
                if (items.Count == PageSize)
                    return new(items, row == candidates[^1] ? null : after.Value.ToString("N"));
            }
            if (candidates.Count <= PageSize) return new(items, null);
        }
        return new(items, after?.ToString("N"));
    }

    // Search by a reported title or source ID. No workspace names, private titles, drafts
    // or actor identifiers cross into the console. A relationship never applies a sanction.
    private async Task<ListPage<SelectionItem>> RelatedAsync(string query, Guid? after, CancellationToken ct)
    {
        if (query.StartsWith("title-", StringComparison.Ordinal)) query = query[6..];
        if (!Guid.TryParseExact(query, "N", out var title) && !Guid.TryParseExact(query, "D", out title))
            return new([], null);
        var rows = await store.RelatedAsync(title, after, PageSize + 1, ct);
        var items = rows.Take(PageSize).Select(row => new SelectionItem(row.GameId, "remix", new Dictionary<string, string>
        {
            ["title"] = TitleBinding.Resource(row.GameId), ["maker"] = row.Credit,
            ["status"] = $"{(row.Held ? "Held" : "Remix")} of {row.SourceGameId:D} · release {row.ReleaseId:D}",
            ["retiredAt"] = ""
        }, [])).ToList();
        return new(items, rows.Count > PageSize ? rows[PageSize - 1].GameId.ToString("N") : null);
    }

    private async Task<ListPage<SelectionItem>> RetiredAsync(string query, RetiredTitle? after, CancellationToken ct)
    {
        Guid? title = null;
        if (query.Length > 0)
        {
            if (query.StartsWith(app.Id + " ", StringComparison.Ordinal)) query = query[(app.Id.Length + 1)..];
            if (query.StartsWith("title-", StringComparison.Ordinal)) query = query["title-".Length..];
            if (!Guid.TryParseExact(query, "N", out var id) && !Guid.TryParseExact(query, "D", out id))
                return new([], null);
            title = id;
        }

        var rows = await store.RetiredAsync(app.Id, title, after, PageSize + 1, ct);
        var items = rows.Take(PageSize).Select(row => new SelectionItem(row.Id, "retired", new Dictionary<string, string>
        {
            ["title"] = $"{app.Id} {TitleBinding.Resource(row.Id)}", ["maker"] = "", ["status"] = "",
            ["retiredAt"] = row.At.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)
        }, [])).ToList();
        return new(items, rows.Count > PageSize ? rows[PageSize - 1].Cursor : null);
    }
}

public enum SelectionOutcome { Applied, NotFound, Stale, RequestConflict, NotFeaturable }

public sealed record SelectionResult(SelectionOutcome Outcome, string? Revision = null);

public sealed record SelectTitleCommand(string Subject, Guid ItemId, string Revision, bool Featured, string Reason,
    Guid RequestId) : IRequest<SelectionResult>;

public sealed class SelectTitleCommandValidator : AbstractValidator<SelectTitleCommand>
{
    public SelectTitleCommandValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty();
        RuleFor(x => x.ItemId).NotEmpty();
        RuleFor(x => x.Revision).NotEmpty().Matches("^[a-zA-Z0-9_-]{1,128}\\z");
        RuleFor(x => x.Reason).Must(x => PlainText.Fits(x, 500)).WithMessage("Give a reason of up to 500 characters, or none.");
    }
}

public sealed class SelectTitleCommandHandler(AdministrationAccess administration, ITitleSelections store,
    SelectionEligibility eligibility, IAdministrationReceipts receipts, IUnitOfWork work) : IRequestHandler<SelectTitleCommand, SelectionResult>
{
    public async Task<SelectionResult> Handle(SelectTitleCommand request, CancellationToken cancellationToken)
    {
        var capability = request.Featured ? "titles.feature" : "titles.unfeature";
        if (!await administration.AdmitsAsync(request.Subject, capability, cancellationToken)) return new(SelectionOutcome.NotFound);
        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(request)));
        await using var transaction = await work.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken);
        if (await receipts.LockRequestAsync(request.RequestId, cancellationToken) is { } receipt)
            return receipt.Fingerprint == fingerprint
                ? new(SelectionOutcome.Applied, receipt.Revision) : new(SelectionOutcome.RequestConflict);

        var title = await store.LockTitleAsync(request.ItemId, cancellationToken);
        if (title is null) return new(SelectionOutcome.NotFound);
        if (title.Revision != request.Revision || title.Featured == request.Featured)
            return new(SelectionOutcome.Stale);
        if (request.Featured && !(await eligibility.EligibleAsync([title], request.Subject, cancellationToken))
                .ContainsKey(request.ItemId))
            return new(SelectionOutcome.NotFeaturable);
        var revision = await store.ApplyAsync(request.ItemId, request.Featured, cancellationToken);
        receipts.Record(request.RequestId, fingerprint, revision);
        await work.SaveAsync(SaveConflict.None, cancellationToken);
        await transaction.CommitAsync(SaveConflict.None, cancellationToken);
        return new(SelectionOutcome.Applied, revision);
    }
}
