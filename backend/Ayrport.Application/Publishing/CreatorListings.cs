using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using Ayrport.Application.Plays;
using FluentValidation;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Contracts.Problems;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Ayrport.Application.Publishing;

/// <summary><c>GET /api/games/{gameId}/listing</c>: where the sale or the tips of a title stand, for an owner of its workspace.</summary>
public sealed record GetListing(string? Subject, Guid GameId) : IRequest<TitleListing?>;

public sealed class GetListingHandler(IStudioGameStore games, TitleSales sales) : IRequestHandler<GetListing, TitleListing?>
{
    public async Task<TitleListing?> Handle(GetListing request, CancellationToken ct)
    {
        if (await games.FindAsync(request.GameId, false, ct) is not { } game || !sales.Available(game) ||
            !await sales.OwnsAsync(game, request.Subject, ct)) return null;
        var listing = new TitleListing(await sales.ReadAsync(game, request.Subject!, ct));
        return game is { ActiveReleaseId: { } release, CreatorPrice: > 0 }
            ? listing with { SampleIssue = await sales.IssueAsync(game, request.Subject!, release, ct) } : listing;
    }
}

/// <summary>
/// <c>GET /api/games/{gameId}/listing/sales[?days=n]</c>: what an owner sold of the title over the same days as its
/// <see cref="GetGamePlayStatsQuery"/>, and altogether. Accounts keeps the sales, and answers only to who gets the money.
/// </summary>
public sealed record GetTitleSales(string? Subject, Guid GameId, int Days = 30) : IRequest<IReadOnlyList<CommerceSales>?>;

public sealed class GetTitleSalesValidator : AbstractValidator<GetTitleSales>
{
    public GetTitleSalesValidator() =>
        RuleFor(x => x.Days).InclusiveBetween(1, PlayStats.PlayerDays - 1).WithMessage("Days must be between 1 and 30.");
}

public sealed class GetTitleSalesHandler(IStudioGameStore games, TitleSales sales)
    : IRequestHandler<GetTitleSales, IReadOnlyList<CommerceSales>?>
{
    public async Task<IReadOnlyList<CommerceSales>?> Handle(GetTitleSales request, CancellationToken ct) =>
        await games.FindAsync(request.GameId, false, ct) is { } game && sales.Available(game) &&
        await sales.OwnsAsync(game, request.Subject, ct) ? await sales.SoldAsync(game, request.Subject!, request.Days, ct) : null;
}

/// <summary>
/// <c>POST /api/games/{gameId}/listing</c>: an owner stops selling a published title, or puts it on sale again after that,
/// after a review sent it back or after Accounts couldn't be reached. Everything else that changes a sale is part of
/// saving, publishing and activating.
/// </summary>
/// <param name="Release">Another release of a title that people may have bought, for the review that it needs before they get it.</param>
public sealed record ChangeListing(string? Subject, Guid GameId, bool Offer, Guid? Release = null) : IRequest<TitleListing?>;

public sealed class ChangeListingHandler(IStudioGameStore games, IGameReleaseStore releases, TitleSales sales)
    : IRequestHandler<ChangeListing, TitleListing?>
{
    public async Task<TitleListing?> Handle(ChangeListing request, CancellationToken ct)
    {
        if (await games.FindAsync(request.GameId, false, ct) is not { CreatorPrice: > 0 } game || !sales.Available(game) ||
            !await sales.OwnsAsync(game, request.Subject, ct)) return null;
        var subject = request.Subject!;
        if (!request.Offer) return new(await sales.PauseAsync(game, subject, ct));
        if (request.Release is { } other)
        {
            if (!game.CreatorSale || other == game.ActiveReleaseId ||
                await releases.FindReleaseAsync(game.Id, other, validatedOnly: true, edit: false, ct) is null)
                throw new RuleException(409, "Choose another version of this paid title.");
        }
        else if (!game.IsPublished) throw new RuleException(409, "Publish the title first.");
        await sales.CheckAsync(game, subject, ct, request.Release);
        return new(await sales.OfferAsync(game, subject, ct, request.Release));
    }
}

/// <summary>
/// Takes what a title costs to Accounts, which reviews it and sells it. A paid title is locked in Ayrport from the moment its
/// owner saves a price, so nothing that goes wrong on the way gives it away.
/// </summary>
public sealed class TitleSales(CreatorMarket market, IWorkspaceMemberships memberships, IWorkspaceEntitlements rights,
    GameReadService access, TimeProvider clock, FoundingCatalogOptions founding, CatalogOptions catalog,
    ILogger<TitleSales> logger)
{
    public bool Available(IEditableGame game) => game.RemixCredit is null && market.Enabled(game.Id) &&
        (game.CreatorProduct is null || game.CreatorProduct == market.Product);

    public string Product => market.Product;

    public async Task<bool> OwnsAsync(IEditableGame game, string? subject, CancellationToken ct) =>
        subject is not null && founding.Allows(subject, game.WorkspaceId) &&
        await memberships.GetAsync(game.WorkspaceId, subject, ct) is { Role: WorkspaceRole.Owner } owner &&
        owner.WorkspaceId == game.WorkspaceId && owner.Subject == subject;

    public async Task RequireOwnerAsync(IEditableGame game, string? subject, string message, CancellationToken ct)
    {
        if (!Available(game)) throw new RuleException(409, "Titles can’t be sold on this Ayrport right now.");
        if (!await OwnsAsync(game, subject, ct)) throw new RuleException(403, message);
    }

    public Task<CommerceListing> ReadAsync(IEditableGame game, string subject, CancellationToken ct) =>
        market.SendAsync(game, subject, null, null, ct);

    public Task<IReadOnlyList<CommerceSales>> SoldAsync(IEditableGame game, string subject, int days, CancellationToken ct) =>
        market.SalesAsync(game, subject, days, ct);

    /// <summary>Why this release can't be sold, in words for its creator; null when it can.</summary>
    /// <param name="opening">Asked before the save that makes the title public.</param>
    public async Task<string?> IssueAsync(IEditableGame game, string subject, Guid release, CancellationToken ct, bool opening = false)
    {
        var grant = await rights.GetAsync(game.WorkspaceId, ct);
        var actor = await memberships.GetAsync(game.WorkspaceId, subject, ct);
        if (actor is not { Role: WorkspaceRole.Owner } || actor.Subject != subject || actor.WorkspaceId != game.WorkspaceId)
            return "Only a current workspace owner can offer this title.";
        if (GameAccess.CanPublish(game.WorkspaceId, subject, actor, grant,
                clock.GetUtcNow()) != AccessDecision.Allowed || await access.PlayReturnsAtAsync(grant, null, ct) is not null)
            return "This workspace can’t sell anything right now. Check its plan and its downloads this month.";
        if (game.IsHidden) return "A moderator hid this title.";
        if (game.Audience != GameAudience.Public) return "A title with a price has to be open to everyone.";
        if (!catalog.Enabled(game.Kind) || !market.CanDeliver(game.Kind) ||
            game.ActiveReleaseId is not null && (game.IsPublished ? await access.ReadNoticeAsync(game.Id, null, ct)
                : await access.ReadAsync(game.Id, subject, preview: true, cancellationToken: ct)).Game is null)
            return "This title can’t be opened right now, so it can’t be sold.";
        if (game.Title.Length > 120) return "Shorten the title to 120 characters.";
        if (game.CreatorSale)
            return await market.Bindings.SampleIssueAsync(game.Id, release, game.Kind,
                live: game.IsPublished && release == game.ActiveReleaseId, ct, opening);
        return await market.Bindings.CommercialTypeAsync(game.Id, release, ct) is null
            ? ITitleBindings.ClassificationIssue : null;
    }

    /// <summary>Refuses what Accounts wouldn't take, before a change that would lock the title or show it.</summary>
    public async Task CheckAsync(IEditableGame game, string subject, CancellationToken ct, Guid? release = null,
        bool opening = false)
    {
        if ((release ?? game.ActiveReleaseId) is not { } offered) throw new RuleException(409, "Choose a version first.");
        if (await IssueAsync(game, subject, offered, ct, opening) is { } issue) throw new RuleException(400, issue);
        CheckSeller(game, await ReadAsync(game, subject, ct));
    }

    private static void CheckSeller(IEditableGame game, CommerceListing status)
    {
        if (status.State == "suspended")
            throw new RuleException(403, "We stopped the sale of this title. Contact us before you offer it again.");
        if (status.Shared)
        {
            if (status.Amount != game.CreatorPrice)
                throw new RuleException(403, "Another owner of this workspace sells this title. Only they can change its price.");
            return;
        }
        if (status.Seller switch
        {
            SellerStep.Apply => "Apply as a seller first.",
            SellerStep.Review => "Your seller application is still in review. You can publish this title with a price once it is approved.",
            SellerStep.Attention => "Your seller settings need your attention first.",
            _ => null
        } is { } step) throw new RuleException(409, step);
        CheckPrice(game.CreatorPrice, status.Policy);
    }

    public static void CheckPrice(long cents, CreatorPolicy policy)
    {
        if (cents < policy.MinimumCents || cents > policy.MaximumCents)
            throw new RuleException(400, FormattableString.Invariant(
                $"Choose a price from ${policy.MinimumCents / 100m:0.00} to ${policy.MaximumCents / 100m:0.00}."));
    }

    /// <summary>
    /// Offers the title as it is now. It is on sale at once when a review approved exactly this, and otherwise as soon
    /// as one does.
    /// </summary>
    public async Task<CommerceListing> OfferAsync(IEditableGame game, string subject, CancellationToken ct, Guid? release = null)
    {
        await market.FlushAsync(game.Id, ct);
        if (await market.Bindings.WaitingAsync(game.Id, ct))
            throw new RuleException(409, "An earlier change of this sale is still on its way. Try again in a minute.");
        var status = await ReadAsync(game, subject, ct);
        CheckSeller(game, status);
        await RequireOwnerAsync(game, subject, "Only a current workspace owner can offer this title.", ct);
        if ((release ?? game.ActiveReleaseId) is not { } offered)
            throw new RuleException(409, "Choose a version first.");
        if (game.CreatorSale && await market.Bindings.SampleIssueAsync(game.Id, offered, game.Kind,
                live: game.IsPublished && offered == game.ActiveReleaseId, ct) is { } issue)
            throw new RuleException(409, issue);
        return status.State is "pending" or "active" && status.Amount == game.CreatorPrice && status.Label == game.Title &&
            status.Version == (release ?? game.ActiveReleaseId)?.ToString()
            ? status : await market.SendAsync(game, subject, "offer", status, ct, release);
    }

    /// <summary>
    /// Tells Accounts about a change that is already saved. A failure leaves the title locked and off sale, which Studio
    /// shows with a button to try again.
    /// </summary>
    /// <param name="priceOnly">A paused sale stays paused, and a release in review stays the one in review.</param>
    public async Task FollowAsync(IEditableGame game, string? subject, bool priceOnly, CancellationToken ct)
    {
        try
        {
            if (!Available(game) || game is not { IsPublished: true, CreatorPrice: > 0, ActiveReleaseId: { } release } ||
                !await OwnsAsync(game, subject, ct) || await IssueAsync(game, subject!, release, ct) is not null) return;
            if (priceOnly && await ReadAsync(game, subject!, ct) is { State: not "new" } status)
            {
                CheckSeller(game, status);
                if (await OwnsAsync(game, subject, ct))
                    await market.SendAsync(game, subject!, "price", status, ct);
            }
            else await OfferAsync(game, subject!, ct);
        }
        catch (ProblemException ex)
        {
            logger.LogWarning(ex, "The sale of {Game} doesn't follow its last change yet", game.Id);
        }
    }

    public async Task<CommerceListing> PauseAsync(IEditableGame game, string subject, CancellationToken ct)
    {
        var status = await ReadAsync(game, subject, ct);
        await RequireOwnerAsync(game, subject, "Only a current workspace owner can pause this title.", ct);
        return status.State == "active" ? await market.SendAsync(game, subject, "pause", status, ct) : status;
    }
}
