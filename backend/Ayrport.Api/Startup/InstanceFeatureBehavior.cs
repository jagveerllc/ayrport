using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Ayrport.Application.Discussion;
using Ayrport.Application.Gamelets;
using Ayrport.Application.GameServices;
using Ayrport.Application.Jams;
using Ayrport.Application.Media;
using Ayrport.Application.Plays;
using Ayrport.Application.Publishing;
using Ayrport.Application.Sharing;
using Ayrport.Application.Works;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime;
using MediatR;

namespace Ayrport.Api.Startup;

/// <summary>
/// A negative gate before validation and all side effects. HTTP, API keys and MCP share these
/// requests. Existing authorization, purchase, audience and quota checks still run when allowed.
/// Removing a publication, withdrawing a share, exporting data and managing a hold remain available.
/// </summary>
internal sealed class InstanceFeatureBehavior<TRequest, TResponse>(InstanceConfiguration configuration,
    CatalogOptions catalog, IGameRepository games, StoryOptions stories, StudioMediaOptions studioMedia)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var allowed = request switch
        {
            // Switching off new media work preserves export and removal of existing private sources.
            ReserveWorkspaceAsset or StoreWorkspaceAsset => studioMedia.Enabled,
            UploadGameMediaCommand { AssetVersionIds.Length: > 0 } or
                UploadTrackCommand { AssetVersionIds.Length: > 0 } when !studioMedia.Enabled => false,
            ListWorkspaceAssets or ReadWorkspaceAsset or DeleteWorkspaceAsset => true,
            // Closing a sale and checking status must remain possible when publishing is suspended.
            GetListing or GetTitleSales or ChangeListing { Offer: false } => true,
            ChangeListing or SaveCollectionCommand { Visibility: not CollectionVisibility.Private } or SaveJamCommand or EnterJamCommand =>
                configuration.Enabled("publishing") && configuration.Enabled("discovery") && configuration.Enabled("delivery"),
            ChangeDiscussionCommand { Action: PostComment } => configuration.Enabled("publishing") && configuration.Enabled("delivery"),
            ListCatalogQuery or ListSimilarGamesQuery or ExploreQuery or MarkCardSeenCommand or ListWorksQuery or ResolveWorksQuery
                or ListCollectionsQuery or ResolveCollectionsQuery or GetCollectionQuery or SaveCollectionCommand or ReadCollectionCoverQuery
                or ListSavedCollectionsQuery or KeepCollectionCommand
                or ListJamsQuery or GetJamQuery or VoteInJamCommand =>
                configuration.Enabled("discovery") && configuration.Enabled("delivery"),
            // Comments go with the title they are about. Deleting or hiding one stays possible.
            ReadCommentsQuery or ChangeDiscussionCommand { Action: LikeComment }
                or GetGameDetailsQuery or ConfirmNoticeCommand or ReadGameMediaQuery or LaunchGameCommand
                or ContinueReadingQuery or ListRecentGamesQuery or CallGameServiceCommand
                or FindLaunchTicketQuery or RedeemLaunchCommand or FindGameFileSessionQuery or GetGameFileQuery
                or RenewGameSessionCommand or ReserveDeliveryCommand or LaunchGamelet or FindGameletTicket or RedeemGamelet
                or FindProjectFileSession or GetWorkQuery or ReadWorkImageQuery or OpenTrackQuery => configuration.Enabled("delivery"),
            UploadPackageCommand or StoreUploadPartCommand or UploadGameMediaCommand or UploadCollectionCoverCommand or UploadTrackCommand or StartWorkCommand =>
                configuration.Enabled("publishing") && configuration.Enabled("processing"),
            CreateGameCommand or CreateEditionCommand or GetTrackStatusQuery or UpdateGameCommand or ActivateReleaseCommand or UpdateReleaseDetailsCommand
                or UpdateGameMediaCommand or ReorderGameMediaCommand or SaveBoardCommand or SaveAchievementsCommand
                or CreateShareInvitationCommand or RenewShareInvitationCommand or AcceptShareInvitationCommand
                or SetPublicationCommand { Published: true } or ChangeGamelet { Action: GameletChange.Create or GameletChange.Revise }
                or ChangeGamelet { Action: GameletChange.Publish, RevisionId: not null } => configuration.Enabled("publishing"),
            _ => true
        };
        if (!allowed || request is CreateGameCommand { InitialDraft: not null } && !configuration.Enabled("authoring")) throw Unavailable();
        if (request is CreateGameCommand create && CatalogOptions.Known(create.Kind) &&
            (!catalog.Enabled(create.Kind) || create.Kind != "poem" && !configuration.Enabled("processing")))
            throw Unavailable();

        // Resolve persisted kinds here, including for assistants and API keys. A request
        // cannot change the discriminator to bypass policy. Keep withdrawal and export paths open.
        Guid? writeId = request switch
        {
            UpdateGameCommand x => x.GameId,
            ActivateReleaseCommand { ReleaseId: not null } x => x.GameId,
            UpdateReleaseDetailsCommand x => x.GameId,
            UpdateGameMediaCommand x => x.GameId,
            ReorderGameMediaCommand x => x.GameId,
            UploadGameMediaCommand x => x.GameId,
            UploadPackageCommand x => x.GameId,
            StoreUploadPartCommand x => x.GameId,
            StartWorkCommand x => x.GameId,
            SaveBoardCommand x => x.GameId,
            SaveAchievementsCommand x => x.GameId,
            CreateShareInvitationCommand x => x.GameId,
            RenewShareInvitationCommand x => x.GameId,
            SetPublicationCommand { Published: true } x => x.GameId,
            ChangeGamelet { Action: GameletChange.Create or GameletChange.Revise } x => x.GameId,
            ChangeGamelet { Action: GameletChange.Publish, RevisionId: not null } x => x.GameId,
            _ => null
        };
        // Studio reads do not require publishing permission. Unlike public reads, they don't
        // pass through GameReadService, so apply the same kind boundary here.
        Guid? id = writeId ?? request switch
        {
            GetStudioGameQuery x => x.GameId,
            ListReleasesQuery x => x.GameId,
            GetUploadQuery x => x.GameId,
            GetWorkStatusQuery x => x.GameId,
            GetGamePlayStatsQuery x => x.GameId,
            StudioGamelets x => x.GameId,
            ListStudioMediaQuery x => x.GameId,
            GetStudioMediaQuery x => x.GameId,
            ReadGameMediaQuery { Route: MediaReadRoute.Studio } x => x.GameId,
            ListStudioBoardsQuery x => x.GameId,
            GetStudioAchievementsQuery x => x.GameId,
            ListPeopleSharesQuery x => x.GameId,
            ListShareInvitationsQuery x => x.GameId,
            _ => null
        };
        if (id is { } gameId && await games.GetKindAsync(gameId, cancellationToken) is { } kind &&
            (!catalog.Enabled(kind) || writeId != null && kind == "story" && !stories.Uploads ||
             kind != "game" && request is SaveBoardCommand or SaveAchievementsCommand or ListStudioBoardsQuery or GetStudioAchievementsQuery ||
             PublicationKinds.IsNative(kind) && request is ChangeGamelet or UploadPackageCommand or StoreUploadPartCommand))
            throw Unavailable();
        return await next(cancellationToken);
    }

    /// <summary>What this instance doesn't offer doesn't exist here.</summary>
    private static RuleException Unavailable() => new(StatusCodes.Status404NotFound);
}
