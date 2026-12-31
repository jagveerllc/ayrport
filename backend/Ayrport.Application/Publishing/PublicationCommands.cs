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
/// <c>PUT /api/workspaces/{workspaceId}/works/{workId}</c>: an editor of a workspace that may publish changes the
/// work's details. Changes to a live listing take effect immediately, also who can open it. Private takes it offline.
/// </summary>
/// <param name="Assisted">An assistant asks. It can price a draft that was never public, and makes nothing free.</param>
public sealed record UpdateWorkCommand(string? Subject, string WorkspaceId, Guid WorkId, string? Title,
    string? Description, WorkAudience? Audience, string? StateToken, IReadOnlyList<string>? Labels = null,
    string? Controls = null, IReadOnlyList<string>? InputDevices = null, bool? MobileFriendly = null,
    string? DisplayMode = null, bool DraftOnly = false,
    IReadOnlyList<string>? Tags = null, ContentRating? Rating = null,
    string? SupportUrl = null, string? Color = null, bool? Paid = null, long? Price = null, bool Assisted = false)
    : IRequest<StudioResult<StudioWorkView>>;

public sealed class UpdateWorkCommandValidator : AbstractValidator<UpdateWorkCommand>
{
    public UpdateWorkCommandValidator()
    {
        ClassLevelCascadeMode = CascadeMode.Stop;
        RuleFor(x => x.Title).Must(title => !string.IsNullOrWhiteSpace(title) && title.Trim().Length <= 200)
            .WithMessage(Invalid);
        RuleFor(x => x.Description).Must(description => description is { Length: <= 2000 })
            .WithMessage(Invalid);
        // Without one, the title would become private and go offline.
        RuleFor(x => x.Audience).Must(audience => audience is { } value && Enum.IsDefined(value))
            .WithMessage("Choose who can open the title.");
        RuleFor(x => x.Controls).Must(controls => controls is null || controls.Trim().Length <= WorkDetailsText.MaxControls)
            .WithMessage(Invalid);
        RuleFor(x => x.InputDevices).Must(WorkFacts.InputDevices.IsValid).WithMessage(Invalid);
        RuleFor(x => x.Tags).Must(WorkTags.IsValid).WithMessage(WorkTags.Invalid);
        RuleFor(x => x.Rating).Must(rating => rating is null || rating.IsValid()).WithMessage(
            $"Choose general or mature. Mature titles need content notes, of up to {ContentRating.MaxNotes} characters.");
        RuleFor(x => x.SupportUrl).Must(url => url is null || SupportLink.Read(url) is not null).WithMessage(
            $"A support link is a full https address of up to {SupportLink.MaxLength} characters.");
        RuleFor(x => x.Color).Must(color => color is null || TitleColor.Read(color) is not null)
            .WithMessage("A color is six digits after #, such as #ffb224.");
        // A paid title has a price. A free one can name a tip.
        RuleFor(x => x).Must(x => (x.Paid is null) == (x.Price is null) && x.Price is null or >= 0 and <= 999_999 &&
            !(x.Paid == true && x.Price == 0)).WithMessage("Enter a price.");
        RuleFor(x => x.DisplayMode).Must(mode => mode is null || WorkDisplayModes.IsMode(mode))
            .WithMessage(Invalid);
    }

    private const string Invalid = "Check the title, description and controls.";
}

public sealed class UpdateWorkCommandHandler(
    IStudioWorkStore store, IWorkRepository works, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IWorkspaceDirectory directory, IMakers makers, IWorkLiveDetails live,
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
        var audience = request.Audience!.Value;

        // Check access first, even for missing or outdated tokens. The tracked row covers races until save.
        if (request.StateToken != WorkExpectation.From(work).Token(work.Id))
            return StudioOutcome.Conflict;

        // Check the tracked row, so publishing between a key's read and update cannot widen its access.
        if (request.DraftOnly && (work.IsPublished || audience != work.Audience))
            return StudioOutcome.PublishedWorkEditForbidden;
        var title = request.Title!.Trim();
        var description = request.Description!.Trim();
        var labels = request.Labels is null ? work.Labels : catalog.Labels.Accept(request.Labels);
        var controls = request.Controls?.Trim() ?? work.Controls;
        var devices = request.InputDevices is null
            ? work.InputDevices : WorkFacts.InputDevices.Normalize(request.InputDevices);
        var tags = request.Tags is null ? work.Tags : WorkTags.Normalize(request.Tags);
        var mobile = request.MobileFriendly ?? work.MobileFriendly;
        var rating = request.Rating ?? work.Rating;
        var support = request.SupportUrl is null ? work.SupportUrl : SupportLink.Read(request.SupportUrl)!;
        var color = request.Color is null ? work.Color : TitleColor.Read(request.Color)!;
        var paid = request.Paid ?? work.CreatorSale;
        var price = request.Price ?? work.CreatorPrice;
        if (work.RemixCredit is not null && (paid || price != 0 || support.Length > 0))
            throw new RuleException(403, "A community remix must stay free and keep its grant. Remove the price, tip or support link.");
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
        var displayMode = request.DisplayMode ?? work.DisplayMode;
        var listingChanged = work.Title != title || work.Description != description || work.Audience != audience ||
            !work.Labels.SequenceEqual(labels) || work.Controls != controls ||
            !work.InputDevices.SequenceEqual(devices) ||
            !work.Tags.SequenceEqual(tags) || work.MobileFriendly != mobile ||
            work.Rating != rating || work.SupportUrl != support || work.Color != color || repriced;
        var offline = audience == WorkAudience.Private;
        // Whoever opens it to everyone is seen by everyone.
        var widened = work.IsPublished && audience.IsOpen() && audience > work.Audience;
        if (widened) await makers.RequirePublicAsync(work.WorkspaceId, cancellationToken);
        var refreshListing = listingChanged || work.LiveMetadataRevision != work.MetadataRevision;
        if (!refreshListing && work.DisplayMode == displayMode && !(offline && work.IsPublished))
            return StudioResult<StudioWorkView>.Ok(await StudioWorkView.OfAsync(work, works, catalog.Labels, cancellationToken, market));

        var withdraw = work.IsPublished && (offline || work.Title != title || work.Audience != audience ||
            work.Rating.Suitability != rating.Suitability || repriced && (paid != work.CreatorSale || price == 0));
        work.DisplayMode = displayMode;
        if (listingChanged)
        {
            work.Title = title;
            work.Rating = rating;
            work.SupportUrl = support;
            work.Color = color;
            work.Description = description;
            work.Audience = audience;
            work.Labels = labels;
            work.Controls = controls;
            work.InputDevices = devices;
            work.Tags = tags;
            work.MobileFriendly = mobile;
            work.MetadataRevision++;
        }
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
        if (refreshListing)
            await live.GoLiveAsync(work.Id, cancellationToken);
        if (!(await unitOfWork.SaveAsync(SaveConflict.Concurrency, cancellationToken)).IsSaved)
            return StudioOutcome.Conflict;
        if (withdraw && work.CreatorProduct is not null && market is not null)
            await market.FlushAsync(work.Id, cancellationToken);
        if ((repriced || withdraw) && sales is not null)
            await sales.FollowAsync(work, request.Subject, priceOnly, cancellationToken);
        return StudioResult<StudioWorkView>.Ok(await StudioWorkView.OfAsync(work, works, catalog.Labels, cancellationToken, market));
    }
}

/// <summary>The Studio listing and build that an editor chose to publish.</summary>
public sealed record PublicationTarget(int? Revision, int? LiveRevision, WorkAudience? Audience, Guid? ActiveReleaseId,
    string? StateToken = null)
{
    public bool Matches(IEditableWork work) =>
        Revision == work.MetadataRevision && LiveRevision == work.LiveMetadataRevision &&
        Audience == work.Audience && ActiveReleaseId != null && ActiveReleaseId == work.ActiveReleaseId &&
        (StateToken is null || StateToken == WorkExpectation.From(work).Token(work.Id));
}

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/works/{workId}/publication</c>: an editor publishes or unpublishes the work.
/// Publishing needs a workspace that may publish, an audience, a validated active release, no moderator's decision against it,
/// and room under the <c>published_games</c> limit, which
/// is counted under the workspace's quota lock. Unpublishing needs only the editor. <see cref="Published"/> is null
/// when the request had no body.
/// </summary>
/// <param name="Assisted">An assistant asks. Like an API key (<paramref name="RequireTarget"/>), it can't put a paid title on sale.</param>
public sealed record SetPublicationCommand(string? Subject, string WorkspaceId, Guid WorkId, bool? Published,
    WorkExpectation? Expected = null, PublicationTarget? Target = null, bool RequireTarget = false, bool Assisted = false)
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
        if (request.Expected is { } expected && !expected.Matches(work))
            return StudioOutcome.Conflict;
        var subject = request.Subject!;
        var membership = await memberships.GetAsync(work.WorkspaceId, subject, cancellationToken);
        if (membership is not { Role: not WorkspaceRole.Viewer })
            return StudioOutcome.NotFound;

        // Older interactive clients may take a title offline without a target. Honor a target in both directions.
        if ((request.RequireTarget || !published && request.Target is not null) && request.Target?.Matches(work) != true)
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
            if (work.Audience.IsOpen()) await makers.RequirePublicAsync(work.WorkspaceId, cancellationToken);
            // MCP already checked its full state token on this tracked row. Studio must
            // name the target it displayed. Concurrent changes after the read fail on save.
            if (request.Expected is null && request.Target?.Matches(work) != true)
                return StudioOutcome.Conflict;
            if (work.CreatorSale)
            {
                if (request.Assisted || request.RequireTarget)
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
        if (published && !request.Assisted && !request.RequireTarget && sales is not null)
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
                    WorkExpectation.From(work)), cancellationToken)).Outcome;
            }
            // A paid title that can't be sold right now stays offline, for its owner to see why.
            catch (RuleException) when (work.CreatorSale) { continue; }
            if (outcome == StudioOutcome.Ok) restored++;
            else if (restored == 0) return outcome;
            else break;
        }
        return StudioResult<RestoredPublications>.Ok(new(restored, waiting.Length - restored));
    }
}
