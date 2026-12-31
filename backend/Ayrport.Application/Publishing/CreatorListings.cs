using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using Ayrport.Application.Plays;
using FluentValidation;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Contracts.Problems;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Ayrport.Application.Publishing;

/// <summary><c>GET /api/works/{workId}/listing</c>: where the sale or the tips of a title stand, for an owner of its workspace.</summary>
public sealed record GetListing(string? Subject, Guid WorkId) : IRequest<TitleListing?>;

public sealed class GetListingHandler(IStudioWorkStore works, TitleSales sales) : IRequestHandler<GetListing, TitleListing?>
{
    public async Task<TitleListing?> Handle(GetListing request, CancellationToken ct)
    {
        if (await works.FindAsync(request.WorkId, false, ct) is not { } work || !sales.Available(work) ||
            !await sales.OwnsAsync(work, request.Subject, ct)) return null;
        var listing = new TitleListing(await sales.ReadAsync(work, request.Subject!, ct));
        return work is { ActiveReleaseId: { } release, CreatorPrice: > 0 }
            ? listing with { SampleIssue = await sales.IssueAsync(work, request.Subject!, release, ct) } : listing;
    }
}

/// <summary>
/// <c>GET /api/works/{workId}/listing/sales[?days=n]</c>: what an owner sold of the title over the same days as its
/// <see cref="GetWorkPlayStatsQuery"/>, and altogether. Accounts keeps the sales, and answers only to who gets the money.
/// </summary>
public sealed record GetTitleSales(string? Subject, Guid WorkId, int Days = 30) : IRequest<IReadOnlyList<CommerceSales>?>;

public sealed class GetTitleSalesValidator : AbstractValidator<GetTitleSales>
{
    public GetTitleSalesValidator() =>
        RuleFor(x => x.Days).InclusiveBetween(1, PlayStats.PlayerDays - 1).WithMessage("Days must be between 1 and 30.");
}

public sealed class GetTitleSalesHandler(IStudioWorkStore works, TitleSales sales)
    : IRequestHandler<GetTitleSales, IReadOnlyList<CommerceSales>?>
{
    public async Task<IReadOnlyList<CommerceSales>?> Handle(GetTitleSales request, CancellationToken ct) =>
        await works.FindAsync(request.WorkId, false, ct) is { } work && sales.Available(work) &&
        await sales.OwnsAsync(work, request.Subject, ct) ? await sales.SoldAsync(work, request.Subject!, request.Days, ct) : null;
}

/// <summary>
/// <c>POST /api/works/{workId}/listing</c>: an owner stops selling a published title, or puts it on sale again after that,
/// after a review sent it back or after Accounts couldn't be reached. Everything else that changes a sale is part of
/// saving, publishing and activating.
/// </summary>
/// <param name="Release">Another release of a title that people may have bought, for the review that it needs before they get it.</param>
public sealed record ChangeListing(string? Subject, Guid WorkId, bool Offer, Guid? Release = null) : IRequest<TitleListing?>;

public sealed class ChangeListingHandler(IStudioWorkStore works, IWorkReleaseStore releases, TitleSales sales)
    : IRequestHandler<ChangeListing, TitleListing?>
{
    public async Task<TitleListing?> Handle(ChangeListing request, CancellationToken ct)
    {
        if (await works.FindAsync(request.WorkId, false, ct) is not { CreatorPrice: > 0 } work || !sales.Available(work) ||
            !await sales.OwnsAsync(work, request.Subject, ct)) return null;
        var subject = request.Subject!;
        if (!request.Offer) return new(await sales.PauseAsync(work, subject, ct));
        if (request.Release is { } other)
        {
            if (!work.CreatorSale || other == work.ActiveReleaseId ||
                await releases.FindReleaseAsync(work.Id, other, validatedOnly: true, edit: false, ct) is null)
                throw new RuleException(409, "Choose another version of this paid title.");
        }
        else if (!work.IsPublished) throw new RuleException(409, "Publish the title first.");
        await sales.CheckAsync(work, subject, ct, request.Release);
        return new(await sales.OfferAsync(work, subject, ct, request.Release));
    }
}

/// <summary>
/// Takes what a title costs to Accounts, which reviews it and sells it. A paid title is locked in Ayrport from the moment its
/// owner saves a price, so nothing that goes wrong on the way gives it away.
/// </summary>
public sealed class TitleSales(CreatorMarket market, IWorkspaceMemberships memberships, IWorkspaceEntitlements rights,
    WorkReadService access, TimeProvider clock, FoundingCatalogOptions founding,
    ILogger<TitleSales> logger)
{
    public bool Available(IEditableWork work) => work.RemixCredit is null && market.Enabled(work.Id) &&
        (work.CreatorProduct is null || work.CreatorProduct == market.Product);

    public string Product => market.Product;

    public async Task<bool> OwnsAsync(IEditableWork work, string? subject, CancellationToken ct) =>
        subject is not null && founding.Allows(subject, work.WorkspaceId) &&
        await memberships.GetAsync(work.WorkspaceId, subject, ct) is { Role: WorkspaceRole.Owner } owner &&
        owner.WorkspaceId == work.WorkspaceId && owner.Subject == subject;

    public async Task RequireOwnerAsync(IEditableWork work, string? subject, string message, CancellationToken ct)
    {
        if (!Available(work)) throw new RuleException(409, "Titles can’t be sold on this Ayrport right now.");
        if (!await OwnsAsync(work, subject, ct)) throw new RuleException(403, message);
    }

    public Task<CommerceListing> ReadAsync(IEditableWork work, string subject, CancellationToken ct) =>
        market.SendAsync(work, subject, null, null, ct);

    public Task<IReadOnlyList<CommerceSales>> SoldAsync(IEditableWork work, string subject, int days, CancellationToken ct) =>
        market.SalesAsync(work, subject, days, ct);

    /// <summary>Why this release can't be sold, in words for its creator; null when it can.</summary>
    /// <param name="opening">Asked before the save that makes the title public.</param>
    public async Task<string?> IssueAsync(IEditableWork work, string subject, Guid release, CancellationToken ct, bool opening = false)
    {
        var grant = await rights.GetAsync(work.WorkspaceId, ct);
        var actor = await memberships.GetAsync(work.WorkspaceId, subject, ct);
        if (actor is not { Role: WorkspaceRole.Owner } || actor.Subject != subject || actor.WorkspaceId != work.WorkspaceId)
            return "Only a current workspace owner can offer this title.";
        if (WorkAccess.CanPublish(work.WorkspaceId, subject, actor, grant,
                clock.GetUtcNow()) != AccessDecision.Allowed || await access.PlayReturnsAtAsync(grant, null, ct) is not null)
            return "This workspace can’t sell anything right now. Check its plan and its downloads this month.";
        if (work.IsHidden) return "A moderator hid this title.";
        if (work.Audience != WorkAudience.Public) return "A title with a price has to be open to everyone.";
        if (!market.CanDeliver ||
            work.ActiveReleaseId is not null && (work.IsPublished ? await access.ReadNoticeAsync(work.Id, null, ct)
                : await access.ReadAsync(work.Id, subject, preview: true, cancellationToken: ct)).Work is null)
            return "This title can’t be opened right now, so it can’t be sold.";
        if (work.CreatorSale)
            return await market.Bindings.SampleIssueAsync(work.Id, release,
                live: work.IsPublished && release == work.ActiveReleaseId, ct, opening);
        return await market.Bindings.OfferingAsync(work.Id, release, ct) is null
            ? ITitleBindings.ClassificationIssue : null;
    }

    /// <summary>Refuses what Accounts wouldn't take, before a change that would lock the title or show it.</summary>
    public async Task CheckAsync(IEditableWork work, string subject, CancellationToken ct, Guid? release = null,
        bool opening = false)
    {
        if ((release ?? work.ActiveReleaseId) is not { } offered) throw new RuleException(409, "Choose a version first.");
        if (await IssueAsync(work, subject, offered, ct, opening) is { } issue) throw new RuleException(400, issue);
        CheckSeller(work, await ReadAsync(work, subject, ct));
    }

    private static void CheckSeller(IEditableWork work, CommerceListing status)
    {
        if (status.State == "suspended")
            throw new RuleException(403, "We stopped the sale of this title. Contact us before you offer it again.");
        if (status.Shared)
        {
            if (status.Amount != work.CreatorPrice)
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
        CheckPrice(work.CreatorPrice, status.Policy);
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
    public async Task<CommerceListing> OfferAsync(IEditableWork work, string subject, CancellationToken ct, Guid? release = null)
    {
        await market.FlushAsync(work.Id, ct);
        if (await market.Bindings.WaitingAsync(work.Id, ct))
            throw new RuleException(409, "An earlier change of this sale is still on its way. Try again in a minute.");
        var status = await ReadAsync(work, subject, ct);
        CheckSeller(work, status);
        await RequireOwnerAsync(work, subject, "Only a current workspace owner can offer this title.", ct);
        if ((release ?? work.ActiveReleaseId) is not { } offered)
            throw new RuleException(409, "Choose a version first.");
        if (work.CreatorSale && await market.Bindings.SampleIssueAsync(work.Id, offered,
                live: work.IsPublished && offered == work.ActiveReleaseId, ct) is { } issue)
            throw new RuleException(409, issue);
        // A version is offered under the title that it has itself, which is the title's own once it is active.
        var label = (await market.Bindings.OfferingAsync(work.Id, offered, ct))?.Title ?? work.Title;
        return status.State is "pending" or "active" && status.Amount == work.CreatorPrice && status.Label == label &&
            status.Version == offered.ToString()
            ? status : await market.SendAsync(work, subject, "offer", status, ct, release);
    }

    /// <summary>
    /// Tells Accounts about a change that is already saved. A failure leaves the title locked and off sale, which Studio
    /// shows with a button to try again.
    /// </summary>
    /// <param name="priceOnly">A paused sale stays paused, and a release in review stays the one in review.</param>
    public async Task FollowAsync(IEditableWork work, string? subject, bool priceOnly, CancellationToken ct)
    {
        try
        {
            if (!Available(work) || work is not { IsPublished: true, CreatorPrice: > 0, ActiveReleaseId: { } release } ||
                !await OwnsAsync(work, subject, ct) || await IssueAsync(work, subject!, release, ct) is not null) return;
            if (priceOnly && await ReadAsync(work, subject!, ct) is { State: not "new" } status)
            {
                CheckSeller(work, status);
                if (await OwnsAsync(work, subject, ct))
                    await market.SendAsync(work, subject!, "price", status, ct);
            }
            else await OfferAsync(work, subject!, ct);
        }
        catch (ProblemException ex)
        {
            logger.LogWarning(ex, "The sale of {Work} doesn't follow its last change yet", work.Id);
        }
    }

    public async Task<CommerceListing> PauseAsync(IEditableWork work, string subject, CancellationToken ct)
    {
        var status = await ReadAsync(work, subject, ct);
        await RequireOwnerAsync(work, subject, "Only a current workspace owner can pause this title.", ct);
        return status.State == "active" ? await market.SendAsync(work, subject, "pause", status, ct) : status;
    }
}
