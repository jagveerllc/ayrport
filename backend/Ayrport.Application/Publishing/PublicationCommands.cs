using System.Data;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Contracts.Problems;
using MediatR;

namespace Ayrport.Application.Publishing;

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/works/{workId}</c>: the studio's view of a work, for the editors (not
/// Viewers) of the workspace that owns it.
/// </summary>
public sealed record GetStudioWorkQuery(string? Subject, string WorkspaceId, Guid WorkId)
    : IRequest<StudioResult<StudioWorkView>>;

public sealed class GetStudioWorkQueryHandler(
    IStudioWorkStore store, IWorkRepository works, IWorkspaceMemberships memberships, CatalogOptions catalog,
    CreatorMarket? market = null)
    : IRequestHandler<GetStudioWorkQuery, StudioResult<StudioWorkView>>
{
    public async Task<StudioResult<StudioWorkView>> Handle(GetStudioWorkQuery request,
        CancellationToken cancellationToken)
    {
        var work = await store.FindAsync(request.WorkId, edit: false, cancellationToken);
        if (work is null || work.WorkspaceId != request.WorkspaceId ||
            !await StudioAccess.IsEditorAsync(memberships, work.WorkspaceId, request.Subject, cancellationToken))
            return StudioOutcome.NotFound;
        return StudioResult<StudioWorkView>.Ok(
            await StudioWorkView.OfAsync(work, works, catalog.Labels, cancellationToken, market));
    }
}

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/works/{workId}</c>: an editor of a workspace that may publish changes what isn't in
/// the title's file: who can open it, its labels, its support link, its price and whether people may download it. Changes to a
/// live title take effect immediately. Private takes it offline. What is null stays as it is.
/// </summary>
/// <param name="Assisted">An assistant asks. It can price a draft that was never public, and makes nothing free.</param>
public sealed record UpdateWorkCommand(string? Subject, string WorkspaceId, Guid WorkId, WorkAudience? Audience, string? StateToken,
    IReadOnlyList<string>? Labels = null, string? SupportUrl = null, bool? Download = null, bool? Paid = null, long? Price = null,
    bool DraftOnly = false, bool Assisted = false)
    : IRequest<StudioResult<StudioWorkView>>;

public sealed class UpdateWorkCommandValidator : AbstractValidator<UpdateWorkCommand>
{
    public UpdateWorkCommandValidator()
    {
        ClassLevelCascadeMode = CascadeMode.Stop;
        RuleFor(x => x.Audience).Must(audience => audience is not { } value || Enum.IsDefined(value))
            .WithMessage("Choose who can open the title.");
        RuleFor(x => x.SupportUrl).Must(url => url is null || SupportLink.Read(url) is not null).WithMessage(
            $"A support link is a full https address of up to {SupportLink.MaxLength} characters.");
        // A paid title has a price. A free one can name a tip.
        RuleFor(x => x).Must(x => (x.Paid is null) == (x.Price is null) && x.Price is null or >= 0 and <= 999_999 &&
            !(x.Paid == true && x.Price == 0)).WithMessage("Enter a price.");
    }
}

public sealed class UpdateWorkCommandHandler(
    IStudioWorkStore store, IWorkRepository works, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IWorkspaceDirectory directory, IMakers makers,
    IUnitOfWork unitOfWork, TimeProvider clock, CatalogOptions catalog, CreatorMarket? market = null,
    TitleSales? sales = null)
    : IRequestHandler<UpdateWorkCommand, StudioResult<StudioWorkView>>
{
    public async Task<StudioResult<StudioWorkView>> Handle(UpdateWorkCommand request,
        CancellationToken cancellationToken)
    {
        var work = await store.FindAsync(request.WorkId, edit: true, cancellationToken);
        if (work is null || work.WorkspaceId != request.WorkspaceId)
            return StudioOutcome.NotFound;
        var decision = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, work.WorkspaceId,
            request.Subject, cancellationToken);
        if (decision != AccessDecision.Allowed)
            return StudioAccess.Refusal(decision);
        if (work.IsHidden)
            return StudioOutcome.Hidden;
        var audience = request.Audience ?? work.Audience;

        // Check access first, even for missing or outdated tokens. The tracked row covers races until save.
        if (!StateTokens.Matches(request.StateToken, work))
            return StudioOutcome.Conflict;

        // Check the tracked row, so publishing between a key's read and update cannot widen its access.
        if (request.DraftOnly && (work.IsPublished || audience != work.Audience))
            return StudioOutcome.PublishedWorkEditForbidden;
        var labels = request.Labels is null ? work.Labels : catalog.Labels.Accept(request.Labels);
        var support = request.SupportUrl is null ? work.SupportUrl : SupportLink.Read(request.SupportUrl)!;
        var download = request.Download ?? work.Download;
        var paid = request.Paid ?? work.CreatorSale;
        var price = request.Price ?? work.CreatorPrice;
        if (work.RemixCredit is not null && (paid || price != 0 || support.Length > 0 || download))
            throw new RuleException(403, "A community remix stays free and on this site, and keeps its grant. " +
                "Remove the price, tip, support link or download.");
        if (download && (paid || market?.OperatorSale(work.Id) == true))
            throw new RuleException(409, "A title for sale can’t be downloaded. Turn off its price or its download.");
        var repriced = paid != work.CreatorSale || price != work.CreatorPrice;
        if (repriced)
        {
            if (sales is null) return StudioOutcome.NotFound;
            if (request.Assisted && (!paid || work.IsPublished || work.FirstPublishedAt is not null))
                throw new RuleException(403, "An assistant can only set the price of a draft that was never public. Its owner changes everything else about it in Studio.");
            await sales.RequireOwnerAsync(work, request.Subject, "Only an owner of the workspace can change what a title costs.",
                cancellationToken);
            // Studio shows the limits next to the price. An assistant hears of them here.
            if (request.Assisted) TitleSales.CheckPrice(price, (await sales.ReadAsync(work, request.Subject!, cancellationToken)).Policy);
        }
        if (audience == WorkAudience.Team && work.Audience != WorkAudience.Team &&
            await directory.FindAsync(request.Subject!, work.WorkspaceId, cancellationToken) is not { Kind: "Team" })
            return StudioOutcome.TeamRequired;
        var offline = audience == WorkAudience.Private;
        // Whoever opens it to everyone is seen by everyone.
        var widened = work.IsPublished && audience.IsOpen() && audience > work.Audience;
        if (widened && Publicity.Refusal(work, audience) is { } unsaid) return unsaid;
        if (widened) await makers.RequirePublicAsync(work.WorkspaceId, cancellationToken);
        if (work.Audience == audience && work.Labels.SequenceEqual(labels) && work.SupportUrl == support &&
            work.Download == download && !repriced && !(offline && work.IsPublished))
            return StudioResult<StudioWorkView>.Ok(await StudioWorkView.OfAsync(work, works, catalog.Labels, cancellationToken, market));

        var withdraw = work.IsPublished && (offline || work.Audience != audience ||
            repriced && (paid != work.CreatorSale || price == 0));
        work.Audience = audience;
        work.Labels = labels;
        work.SupportUrl = support;
        work.Download = download;
        work.MetadataRevision++;
        var priceOnly = repriced && !withdraw && work.CreatorPrice > 0;
        if (repriced)
        {
            work.CreatorProduct ??= sales!.Product;
            work.CreatorSale = paid;
            work.CreatorTips = !paid && price > 0;
            work.CreatorPrice = price;
        }
        if (offline)
        {
            work.IsPublished = false;
            work.PublishedAt = null;
        }
        // A paid title closes with this save, so what a sale needs comes first.
        if (repriced && price > 0 && work.IsPublished) await sales!.CheckAsync(work, request.Subject!, cancellationToken, opening: widened);
        work.UpdatedAt = clock.GetUtcNow();
        if (widened)
        {
            work.PublishedAt = work.UpdatedAt;
            if (audience == WorkAudience.Public) work.FirstPublishedAt ??= work.UpdatedAt;
        }
        if (!(await unitOfWork.SaveAsync(SaveConflict.Concurrency, cancellationToken)).IsSaved)
            return StudioOutcome.Conflict;
        if (withdraw && work.CreatorProduct is not null && market is not null)
            await market.FlushAsync(work.Id, cancellationToken);
        if ((repriced || withdraw) && sales is not null)
            await sales.FollowAsync(work, request.Subject, priceOnly, cancellationToken);
        return StudioResult<StudioWorkView>.Ok(await StudioWorkView.OfAsync(work, works, catalog.Labels, cancellationToken, market));
    }
}

/// <summary>What a title needs before everyone finds it.</summary>
public static class Publicity
{
    /// <summary>
    /// Public titles say whether they are for everyone or for adults. One that nobody finds here (a link, a team) may leave
    /// it open.
    /// </summary>
    public static StudioOutcome? Refusal(IEditableWork work, WorkAudience audience, ContentRating? content = null) =>
        audience == WorkAudience.Public && (content ?? work.Content).Audience == ContentRating.NotSaid
            ? StudioOutcome.AudienceUnknown : null;
}

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/works/{workId}/publication</c>: an editor publishes or unpublishes the work.
/// Publishing needs a workspace that may publish, an audience, a validated active release, no moderator's decision against it,
/// and room under the <c>published_games</c> limit, which
/// is counted under the workspace's quota lock. Unpublishing needs only the editor. <see cref="Published"/> is null
/// when the request had no body.
/// </summary>
/// <param name="StateToken">What the editor saw (<see cref="StateTokens"/>). Publishing needs it, and an API key always does.</param>
/// <param name="Assisted">An assistant asks. Like an API key (<paramref name="ByKey"/>), it can't put a paid title on sale.</param>
public sealed record SetPublicationCommand(string? Subject, string WorkspaceId, Guid WorkId, bool? Published,
    string? StateToken = null, bool ByKey = false, bool Assisted = false)
    : IRequest<StudioResult<StudioWorkView>>;

public sealed class SetPublicationCommandValidator : AbstractValidator<SetPublicationCommand>
{
    public SetPublicationCommandValidator() =>
        RuleFor(x => x.Published).NotNull().WithMessage(
            "Say whether the title should be published.");
}

public sealed class SetPublicationCommandHandler(
    IStudioWorkStore store, IWorkRepository works, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IMakers makers, IUnitOfWork unitOfWork, TimeProvider clock, CatalogOptions catalog,
    CreatorMarket? market = null, TitleSales? sales = null)
    : IRequestHandler<SetPublicationCommand, StudioResult<StudioWorkView>>
{
    private const SaveConflict Handled = SaveConflict.Concurrency | SaveConflict.SerializationFailure;

    public async Task<StudioResult<StudioWorkView>> Handle(SetPublicationCommand request,
        CancellationToken cancellationToken)
    {
        var published = request.Published!.Value;
        var work = await store.FindAsync(request.WorkId, edit: true, cancellationToken);
        if (work is null || work.WorkspaceId != request.WorkspaceId)
            return StudioOutcome.NotFound;
        var subject = request.Subject!;
        var membership = await memberships.GetAsync(work.WorkspaceId, subject, cancellationToken);
        if (membership is not { Role: not WorkspaceRole.Viewer })
            return StudioOutcome.NotFound;

        // Whoever takes a title offline may do it as it is. Changes after this read fail on save.
        if ((published || request.ByKey || request.StateToken is not null) && !StateTokens.Matches(request.StateToken, work))
            return StudioOutcome.Conflict;
        PublishingEntitlement? entitlement = null;
        if (published)
        {
            entitlement = await entitlements.GetAsync(work.WorkspaceId, cancellationToken);
            var permission = WorkAccess.CanPublish(work.WorkspaceId, subject, membership, entitlement,
                clock.GetUtcNow());
            if (permission != AccessDecision.Allowed)
                return StudioAccess.Refusal(permission);
            if (work.Audience == WorkAudience.Private)
                return StudioOutcome.AudienceRequired;
            if (work.IsHidden)
                return StudioOutcome.Hidden;
            var snapshot = await works.GetAsync(work.Id, cancellationToken);
            if (snapshot is null || !snapshot.Access.HasValidatedRelease)
                return StudioOutcome.ReleaseRequired;
            if (Publicity.Refusal(work, work.Audience) is { } unsaid) return unsaid;
            if (work.Audience.IsOpen()) await makers.RequirePublicAsync(work.WorkspaceId, cancellationToken);
            if (work.CreatorSale)
            {
                if (request.Assisted || request.ByKey)
                    throw new RuleException(403, "Publishing a paid title puts it on sale, so its owner does that in Studio.");
                if (sales is null) return StudioOutcome.NotFound;
                await sales.RequireOwnerAsync(work, subject, "Only an owner of the workspace can publish a paid title.", cancellationToken);
                await sales.CheckAsync(work, subject, cancellationToken);
            }
        }
        await using var quotaTransaction = published && !work.IsPublished &&
            entitlement?.Limit("published_games") is not null
            ? await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        if (quotaTransaction is not null &&
            await store.CountPublishedUnderQuotaLockAsync(work.WorkspaceId, cancellationToken) >=
            entitlement!.Limit("published_games"))
            return StudioOutcome.PublishedWorkLimit;
        work.IsPublished = published;
        work.UpdatedAt = clock.GetUtcNow();
        work.PublishedAt = published ? work.UpdatedAt : null;
        if (published && work.Audience == WorkAudience.Public)
            work.FirstPublishedAt ??= work.UpdatedAt;
        var saved = await unitOfWork.SaveAsync(Handled, cancellationToken);
        if (saved.IsSaved && quotaTransaction is not null)
            saved = await quotaTransaction.CommitAsync(Handled, cancellationToken);
        if (!saved.IsSaved)
            return saved.Conflict == SaveConflict.Concurrency
                ? StudioOutcome.Conflict
                : StudioOutcome.PublicationConflict;
        if (!published && work.CreatorProduct is not null && market is not null)
            await market.FlushAsync(work.Id, cancellationToken);
        if (published && !request.Assisted && !request.ByKey && sales is not null)
            await sales.FollowAsync(work, subject, priceOnly: false, cancellationToken);
        return StudioResult<StudioWorkView>.Ok(await StudioWorkView.OfAsync(work, works, catalog.Labels, cancellationToken, market));
    }
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/works/return</c>: publishes the titles again that went offline when the
/// workspace's right to publish ended (<see cref="NewWork.CanReturn"/>), each under the rules of publishing it by
/// hand. It stops at the first one that the plan has no room for.
/// </summary>
public sealed record RestorePublicationsCommand(string? Subject, string WorkspaceId)
    : IRequest<StudioResult<RestoredPublications>>;

/// <summary>How many titles are live again, and how many stayed offline.</summary>
public sealed record RestoredPublications(int Restored, int Offline);

public sealed class RestorePublicationsCommandHandler(ISender sender, IStudioWorkStore store)
    : IRequestHandler<RestorePublicationsCommand, StudioResult<RestoredPublications>>
{
    public async Task<StudioResult<RestoredPublications>> Handle(RestorePublicationsCommand request,
        CancellationToken cancellationToken)
    {
        if (await sender.Send(new ListWorkspaceWorksQuery(request.Subject, request.WorkspaceId), cancellationToken)
            is not { } titles)
            return StudioOutcome.NotFound;
        var waiting = titles.Where(title => title.CanReturn).ToArray();
        var restored = 0;
        foreach (var title in waiting)
        {
            if (await store.FindAsync(title.Id, edit: false, cancellationToken) is not { } work) continue;
            StudioOutcome outcome;
            try
            {
                outcome = (await sender.Send(new SetPublicationCommand(request.Subject, request.WorkspaceId, title.Id, true,
                    StateTokens.Of(work)), cancellationToken)).Outcome;
            }
            // A paid title that can't be sold right now stays offline, for its owner to see why.
            catch (RuleException) when (work.CreatorSale) { continue; }
            if (outcome == StudioOutcome.AudienceUnknown) continue;
            if (outcome == StudioOutcome.Ok) restored++;
            else if (restored == 0) return outcome;
            else break;
        }
        return StudioResult<RestoredPublications>.Ok(new(restored, waiting.Length - restored));
    }
}
