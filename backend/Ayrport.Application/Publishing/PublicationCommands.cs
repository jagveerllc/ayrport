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
/// <c>GET /api/workspaces/{workspaceId}/games/{gameId}</c>: the studio's view of a game, for the editors (not
/// Viewers) of the workspace that owns it.
/// </summary>
public sealed record GetStudioGameQuery(string? Subject, string WorkspaceId, Guid GameId)
    : IRequest<StudioResult<StudioGameView>>;

public sealed class GetStudioGameQueryHandler(
    IStudioGameStore store, IGameRepository games, IWorkspaceMemberships memberships, CatalogOptions catalog,
    CreatorMarket? market = null)
    : IRequestHandler<GetStudioGameQuery, StudioResult<StudioGameView>>
{
    public async Task<StudioResult<StudioGameView>> Handle(GetStudioGameQuery request,
        CancellationToken cancellationToken)
    {
        var game = await store.FindAsync(request.GameId, edit: false, cancellationToken);
        if (game is null || game.WorkspaceId != request.WorkspaceId ||
            !await StudioAccess.IsEditorAsync(memberships, game.WorkspaceId, request.Subject, cancellationToken))
            return StudioOutcome.NotFound;
        return StudioResult<StudioGameView>.Ok(
            await StudioGameView.OfAsync(game, games, catalog.Labels, cancellationToken, market));
    }
}

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/games/{gameId}</c>: an editor of a workspace that may publish changes the
/// game's details. Changes to a live listing take effect immediately, also who can open it. Private takes it offline.
/// </summary>
/// <param name="Assisted">An assistant asks. It can price a draft that was never public, and makes nothing free.</param>
public sealed record UpdateGameCommand(string? Subject, string WorkspaceId, Guid GameId, string? Title,
    string? Description, GameAudience? Audience, string? StateToken, IReadOnlyList<string>? Labels = null,
    string? Controls = null, IReadOnlyList<string>? InputDevices = null, bool? MobileFriendly = null,
    string? DisplayMode = null, bool DraftOnly = false, WorkMetadata? Work = null, string? Kind = null,
    IReadOnlyList<string>? Tags = null, ContentRating? Rating = null,
    string? SupportUrl = null, string? Color = null, bool? Paid = null, long? Price = null, bool Assisted = false)
    : IRequest<StudioResult<StudioGameView>>;

public sealed class UpdateGameCommandValidator : AbstractValidator<UpdateGameCommand>
{
    public UpdateGameCommandValidator()
    {
        ClassLevelCascadeMode = CascadeMode.Stop;
        RuleFor(x => x.Title).Must(title => !string.IsNullOrWhiteSpace(title) && title.Trim().Length <= 200)
            .WithMessage(Invalid);
        RuleFor(x => x.Description).Must(description => description is { Length: <= 2000 })
            .WithMessage(Invalid);
        // Without one, the title would become private and go offline.
        RuleFor(x => x.Audience).Must(audience => audience is { } value && Enum.IsDefined(value))
            .WithMessage("Choose who can open the title.");
        RuleFor(x => x.Controls).Must(controls => controls is null || controls.Trim().Length <= GameDetailsText.MaxControls)
            .WithMessage(Invalid);
        RuleFor(x => x.InputDevices).Must(GameFacts.InputDevices.IsValid).WithMessage(Invalid);
        RuleFor(x => x.Tags).Must(GameTags.IsValid).WithMessage(GameTags.Invalid);
        RuleFor(x => x.Rating).Must(rating => rating is null || rating.IsValid()).WithMessage(
            $"Choose general or mature. Mature titles need content notes, of up to {ContentRating.MaxNotes} characters.");
        RuleFor(x => x.SupportUrl).Must(url => url is null || SupportLink.Read(url) is not null).WithMessage(
            $"A support link is a full https address of up to {SupportLink.MaxLength} characters.");
        RuleFor(x => x.Color).Must(color => color is null || TitleColor.Read(color) is not null)
            .WithMessage("A color is six digits after #, such as #ffb224.");
        // A paid title has a price. A free one can name a tip.
        RuleFor(x => x).Must(x => (x.Paid is null) == (x.Price is null) && x.Price is null or >= 0 and <= 999_999 &&
            !(x.Paid == true && x.Price == 0)).WithMessage("Enter a price.");
        RuleFor(x => x.DisplayMode).Must(mode => mode is null || GameDisplayModes.IsMode(mode))
            .WithMessage(Invalid);
    }

    private const string Invalid = "Check the title, description and controls.";
}

public sealed class UpdateGameCommandHandler(
    IStudioGameStore store, IGameRepository games, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IWorkspaceDirectory directory, IMakers makers, IGameReleaseStore releases,
    IGameLiveDetails live, IUnitOfWork unitOfWork, TimeProvider clock, CatalogOptions catalog, CreatorMarket? market = null,
    TitleSales? sales = null)
    : IRequestHandler<UpdateGameCommand, StudioResult<StudioGameView>>
{
    public async Task<StudioResult<StudioGameView>> Handle(UpdateGameCommand request,
        CancellationToken cancellationToken)
    {
        var game = await store.FindAsync(request.GameId, edit: true, cancellationToken);
        if (game is null || game.WorkspaceId != request.WorkspaceId)
            return StudioOutcome.NotFound;
        var decision = await StudioAccess.CanPublishAsync(memberships, entitlements, clock, game.WorkspaceId,
            request.Subject, cancellationToken);
        if (decision != AccessDecision.Allowed)
            return StudioAccess.Refusal(decision);
        if (game.IsHidden)
            return StudioOutcome.Hidden;
        var audience = request.Audience!.Value;

        // Check access first, even for missing or outdated tokens. The tracked row covers races until save.
        if (request.StateToken != GameExpectation.From(game).Token(game.Id))
            return StudioOutcome.Conflict;

        // Check the tracked row, so publishing between a key's read and update cannot widen its access.
        if (request.DraftOnly && (game.IsPublished || audience != game.Audience))
            return StudioOutcome.PublishedGameEditForbidden;
        if (game.Kind != PublicationKinds.Game)
            return StudioOutcome.NotFound;
        if (request.Kind is not null && game.Kind != request.Kind ||
            request.Work is not null && !PublicationKinds.Valid(game.Kind, request.Work))
            return StudioOutcome.InvalidWork;
        var title = request.Title!.Trim();
        var description = request.Description!.Trim();
        var labels = request.Labels is null ? game.Labels : catalog.Labels.Accept(game.Kind, request.Labels);
        var controls = request.Controls?.Trim() ?? game.Controls;
        var devices = request.InputDevices is null
            ? game.InputDevices : GameFacts.InputDevices.Normalize(request.InputDevices);
        var tags = request.Tags is null ? game.Tags : GameTags.Normalize(request.Tags);
        var mobile = request.MobileFriendly ?? game.MobileFriendly;
        var rating = request.Rating ?? game.Rating;
        var support = request.SupportUrl is null ? game.SupportUrl : SupportLink.Read(request.SupportUrl)!;
        var color = request.Color is null ? game.Color : TitleColor.Read(request.Color)!;
        var paid = request.Paid ?? game.CreatorSale;
        var price = request.Price ?? game.CreatorPrice;
        if (game.RemixCredit is not null && (paid || price != 0 || support.Length > 0 ||
            (request.Work ?? game.Work)?.License is { Length: > 0 }))
            throw new RuleException(403, "A community remix must stay free and keep its grant. Remove the price, tip, support link or separate license.");
        var repriced = paid != game.CreatorSale || price != game.CreatorPrice;
        if (repriced)
        {
            if (sales is null) return StudioOutcome.NotFound;
            if (request.Assisted && (!paid || game.IsPublished || game.FirstPublishedAt is not null))
                throw new RuleException(403, "An assistant can only set the price of a draft that was never public. Its owner changes everything else about it in Studio.");
            await sales.RequireOwnerAsync(game, request.Subject, "Only an owner of the workspace can change what a title costs.",
                cancellationToken);
            // Studio shows the limits next to the price. An assistant hears of them here.
            if (request.Assisted) TitleSales.CheckPrice(price, (await sales.ReadAsync(game, request.Subject!, cancellationToken)).Policy);
        }
        if (audience == GameAudience.Team && game.Audience != GameAudience.Team &&
            await directory.FindAsync(request.Subject!, game.WorkspaceId, cancellationToken) is not { Kind: "Team" })
            return StudioOutcome.TeamRequired;
        var displayMode = request.DisplayMode ?? game.DisplayMode;
        var listingChanged = game.Title != title || game.Description != description || game.Audience != audience ||
            !game.Labels.SequenceEqual(labels) || game.Controls != controls ||
            !game.InputDevices.SequenceEqual(devices) ||
            !game.Tags.SequenceEqual(tags) || game.MobileFriendly != mobile ||
            game.Rating != rating || game.SupportUrl != support || game.Color != color || repriced ||
            request.Work?.Matches(game.Work) == false;
        var offline = audience == GameAudience.Private;
        if (rating.IsMature && game.IsPublished && !offline && !await releases.MayBeMatureAsync(game, cancellationToken))
            return StudioOutcome.GeneralOnly;
        // Whoever opens it to everyone is seen by everyone.
        var widened = game.IsPublished && audience.IsOpen() && audience > game.Audience;
        if (widened) await makers.RequirePublicAsync(game.WorkspaceId, cancellationToken);
        var refreshListing = listingChanged || game.LiveMetadataRevision != game.MetadataRevision;
        if (!refreshListing && game.DisplayMode == displayMode && !(offline && game.IsPublished))
            return StudioResult<StudioGameView>.Ok(await StudioGameView.OfAsync(game, games, catalog.Labels, cancellationToken, market));

        var withdraw = game.IsPublished && (offline || game.Title != title || game.Audience != audience ||
            game.Rating.Suitability != rating.Suitability || repriced && (paid != game.CreatorSale || price == 0));
        game.DisplayMode = displayMode;
        if (listingChanged)
        {
            game.Title = title;
            if (request.Work is not null) game.Work = request.Work;
            game.Rating = rating;
            game.SupportUrl = support;
            game.Color = color;
            game.Description = description;
            game.Audience = audience;
            game.Labels = labels;
            game.Controls = controls;
            game.InputDevices = devices;
            game.Tags = tags;
            game.MobileFriendly = mobile;
            game.MetadataRevision++;
        }
        var priceOnly = repriced && !withdraw && game.CreatorPrice > 0;
        if (repriced)
        {
            game.CreatorProduct ??= sales!.Product;
            game.CreatorSale = paid;
            game.CreatorTips = !paid && price > 0;
            game.CreatorPrice = price;
        }
        if (offline)
        {
            game.IsPublished = false;
            game.PublishedAt = null;
        }
        // A paid title closes with this save, so what a sale needs comes first.
        if (repriced && price > 0 && game.IsPublished) await sales!.CheckAsync(game, request.Subject!, cancellationToken);
        game.UpdatedAt = clock.GetUtcNow();
        if (widened)
        {
            game.PublishedAt = game.UpdatedAt;
            if (audience == GameAudience.Public) game.FirstPublishedAt ??= game.UpdatedAt;
        }
        if (refreshListing)
            await live.GoLiveAsync(game.Id, cancellationToken);
        if (!(await unitOfWork.SaveAsync(SaveConflict.Concurrency, cancellationToken)).IsSaved)
            return StudioOutcome.Conflict;
        if (withdraw && game.CreatorProduct is not null && market is not null)
            await market.FlushAsync(game.Id, cancellationToken);
        if ((repriced || withdraw) && sales is not null)
            await sales.FollowAsync(game, request.Subject, priceOnly, cancellationToken);
        return StudioResult<StudioGameView>.Ok(await StudioGameView.OfAsync(game, games, catalog.Labels, cancellationToken, market));
    }
}

/// <summary>The Studio listing and build that an editor chose to publish.</summary>
public sealed record PublicationTarget(int? Revision, int? LiveRevision, GameAudience? Audience, Guid? ActiveReleaseId,
    string? StateToken = null)
{
    public bool Matches(IEditableGame game) =>
        Revision == game.MetadataRevision && LiveRevision == game.LiveMetadataRevision &&
        Audience == game.Audience && ActiveReleaseId != null && ActiveReleaseId == game.ActiveReleaseId &&
        (StateToken is null || StateToken == GameExpectation.From(game).Token(game.Id));
}

/// <summary>
/// <c>PUT /api/workspaces/{workspaceId}/games/{gameId}/publication</c>: an editor publishes or unpublishes the game.
/// Publishing needs a workspace that may publish, an audience, a validated active release, no moderator's decision against it,
/// and room under the <c>published_games</c> limit, which
/// is counted under the workspace's quota lock. Unpublishing needs only the editor. <see cref="Published"/> is null
/// when the request had no body.
/// </summary>
/// <param name="Assisted">An assistant asks. Like an API key (<paramref name="RequireTarget"/>), it can't put a paid title on sale.</param>
public sealed record SetPublicationCommand(string? Subject, string WorkspaceId, Guid GameId, bool? Published,
    GameExpectation? Expected = null, PublicationTarget? Target = null, bool RequireTarget = false, bool Assisted = false)
    : IRequest<StudioResult<StudioGameView>>;

public sealed class SetPublicationCommandValidator : AbstractValidator<SetPublicationCommand>
{
    public SetPublicationCommandValidator() =>
        RuleFor(x => x.Published).NotNull().WithMessage(
            "Say whether the title should be published.");
}

public sealed class SetPublicationCommandHandler(
    IStudioGameStore store, IGameRepository games, IWorkspaceMemberships memberships,
    IWorkspaceEntitlements entitlements, IMakers makers, IGameReleaseStore releases, IUnitOfWork unitOfWork, TimeProvider clock,
    CatalogOptions catalog, CreatorMarket? market = null, TitleSales? sales = null)
    : IRequestHandler<SetPublicationCommand, StudioResult<StudioGameView>>
{
    private const SaveConflict Handled = SaveConflict.Concurrency | SaveConflict.SerializationFailure;

    public async Task<StudioResult<StudioGameView>> Handle(SetPublicationCommand request,
        CancellationToken cancellationToken)
    {
        var published = request.Published!.Value;
        var game = await store.FindAsync(request.GameId, edit: true, cancellationToken);
        if (game is null || game.WorkspaceId != request.WorkspaceId)
            return StudioOutcome.NotFound;
        if (request.Expected is { } expected && !expected.Matches(game))
            return StudioOutcome.Conflict;
        var subject = request.Subject!;
        var membership = await memberships.GetAsync(game.WorkspaceId, subject, cancellationToken);
        if (membership is not { Role: not WorkspaceRole.Viewer })
            return StudioOutcome.NotFound;

        // Older interactive clients may take a title offline without a target. Honor a target in both directions.
        if ((request.RequireTarget || !published && request.Target is not null) && request.Target?.Matches(game) != true)
            return StudioOutcome.Conflict;
        PublishingEntitlement? entitlement = null;
        if (published)
        {
            entitlement = await entitlements.GetAsync(game.WorkspaceId, cancellationToken);
            var permission = GameAccess.CanPublish(game.WorkspaceId, subject, membership, entitlement,
                clock.GetUtcNow());
            if (permission != AccessDecision.Allowed)
                return StudioAccess.Refusal(permission);
            if (game.Kind != PublicationKinds.Game)
                return StudioOutcome.NotFound;
            if (!PublicationKinds.Valid(game.Kind, game.Work))
                return StudioOutcome.InvalidWork;
            if (game.Audience == GameAudience.Private)
                return StudioOutcome.AudienceRequired;
            if (game.IsHidden)
                return StudioOutcome.Hidden;
            var snapshot = await games.GetAsync(game.Id, cancellationToken);
            if (snapshot is null || !snapshot.Access.HasValidatedRelease)
                return StudioOutcome.ReleaseRequired;
            if (game.Rating.IsMature && !await releases.MayBeMatureAsync(game, cancellationToken))
                return StudioOutcome.GeneralOnly;
            if (game.Audience.IsOpen()) await makers.RequirePublicAsync(game.WorkspaceId, cancellationToken);
            // MCP already checked its full state token on this tracked row. Studio must
            // name the target it displayed. Concurrent changes after the read fail on save.
            if (request.Expected is null && request.Target?.Matches(game) != true)
                return StudioOutcome.Conflict;
            if (game.CreatorSale)
            {
                if (request.Assisted || request.RequireTarget)
                    throw new RuleException(403, "Publishing a paid title puts it on sale, so its owner does that in Studio.");
                if (sales is null) return StudioOutcome.NotFound;
                await sales.RequireOwnerAsync(game, subject, "Only an owner of the workspace can publish a paid title.", cancellationToken);
                await sales.CheckAsync(game, subject, cancellationToken);
            }
        }
        await using var quotaTransaction = published && !game.IsPublished &&
            entitlement?.Limit("published_games") is not null
            ? await unitOfWork.BeginAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;
        if (quotaTransaction is not null &&
            await store.CountPublishedUnderQuotaLockAsync(game.WorkspaceId, cancellationToken) >=
            entitlement!.Limit("published_games"))
            return StudioOutcome.PublishedGameLimit;
        game.IsPublished = published;
        game.UpdatedAt = clock.GetUtcNow();
        game.PublishedAt = published ? game.UpdatedAt : null;
        if (published && game.Audience == GameAudience.Public)
            game.FirstPublishedAt ??= game.UpdatedAt;
        var saved = await unitOfWork.SaveAsync(Handled, cancellationToken);
        if (saved.IsSaved && quotaTransaction is not null)
            saved = await quotaTransaction.CommitAsync(Handled, cancellationToken);
        if (!saved.IsSaved)
            return saved.Conflict == SaveConflict.Concurrency
                ? StudioOutcome.Conflict
                : StudioOutcome.PublicationConflict;
        if (!published && game.CreatorProduct is not null && market is not null)
            await market.FlushAsync(game.Id, cancellationToken);
        if (published && !request.Assisted && !request.RequireTarget && sales is not null)
            await sales.FollowAsync(game, subject, priceOnly: false, cancellationToken);
        return StudioResult<StudioGameView>.Ok(await StudioGameView.OfAsync(game, games, catalog.Labels, cancellationToken, market));
    }
}

/// <summary>
/// <c>POST /api/workspaces/{workspaceId}/games/return</c>: publishes the titles again that went offline when the
/// workspace's right to publish ended (<see cref="GameDraft.CanReturn"/>), each under the rules of publishing it by
/// hand. It stops at the first one that the plan has no room for.
/// </summary>
public sealed record RestorePublicationsCommand(string? Subject, string WorkspaceId)
    : IRequest<StudioResult<RestoredPublications>>;

/// <summary>How many titles are live again, and how many stayed offline.</summary>
public sealed record RestoredPublications(int Restored, int Offline);

public sealed class RestorePublicationsCommandHandler(ISender sender, IStudioGameStore store)
    : IRequestHandler<RestorePublicationsCommand, StudioResult<RestoredPublications>>
{
    public async Task<StudioResult<RestoredPublications>> Handle(RestorePublicationsCommand request,
        CancellationToken cancellationToken)
    {
        if (await sender.Send(new ListWorkspaceGamesQuery(request.Subject, request.WorkspaceId), cancellationToken)
            is not { } titles)
            return StudioOutcome.NotFound;
        var waiting = titles.Where(title => title.CanReturn).ToArray();
        var restored = 0;
        foreach (var title in waiting)
        {
            if (await store.FindAsync(title.Id, edit: false, cancellationToken) is not { } game) continue;
            StudioOutcome outcome;
            try
            {
                outcome = (await sender.Send(new SetPublicationCommand(request.Subject, request.WorkspaceId, title.Id, true,
                    GameExpectation.From(game)), cancellationToken)).Outcome;
            }
            // A paid title that can't be sold right now stays offline, for its owner to see why.
            catch (RuleException) when (game.CreatorSale) { continue; }
            if (outcome == StudioOutcome.Ok) restored++;
            else if (restored == 0) return outcome;
            else break;
        }
        return StudioResult<RestoredPublications>.Ok(new(restored, waiting.Length - restored));
    }
}
