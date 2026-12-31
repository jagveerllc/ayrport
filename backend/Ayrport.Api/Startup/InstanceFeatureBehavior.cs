using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Ayrport.Application.Discussion;
using Ayrport.Application.Previews;
using Ayrport.Application.WorkServices;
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
    StudioMediaOptions studioMedia)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var allowed = request switch
        {
            // Switching off new media work preserves export and removal of existing private sources.
            ReserveWorkspaceAsset or StoreWorkspaceAsset => studioMedia.Enabled,
            UploadWorkMediaCommand { AssetVersionIds.Length: > 0 } when !studioMedia.Enabled => false,
            ListWorkspaceAssets or ReadWorkspaceAsset or DeleteWorkspaceAsset => true,
            // Closing a sale and checking status must remain possible when publishing is suspended.
            GetListing or GetTitleSales or ChangeListing { Offer: false } => true,
            ChangeListing or SaveCollectionCommand { Visibility: not CollectionVisibility.Private } or SaveJamCommand or EnterJamCommand =>
                configuration.Enabled("publishing") && configuration.Enabled("discovery") && configuration.Enabled("delivery"),
            ChangeDiscussionCommand { Action: PostComment } => configuration.Enabled("publishing") && configuration.Enabled("delivery"),
            ListCatalogQuery or ListSimilarWorksQuery or ExploreQuery or MarkCardSeenCommand or ListWorksQuery or ResolveWorksQuery
                or ListCollectionsQuery or ResolveCollectionsQuery or GetCollectionQuery or SaveCollectionCommand or ReadCollectionCoverQuery
                or ListSavedCollectionsQuery or KeepCollectionCommand
                or ListJamsQuery or GetJamQuery or VoteInJamCommand =>
                configuration.Enabled("discovery") && configuration.Enabled("delivery"),
            // Comments go with the title they are about. Deleting or hiding one stays possible.
            ReadCommentsQuery or ChangeDiscussionCommand { Action: LikeComment }
                or GetWorkDetailsQuery or ConfirmNoticeCommand or ReadWorkMediaQuery or LaunchWorkCommand
                or ListRecentWorksQuery or CallWorkServiceCommand
                or FindLaunchTicketQuery or RedeemLaunchCommand or FindWorkFileSessionQuery or GetWorkFileQuery
                or RenewWorkSessionCommand or ReserveDeliveryCommand or LaunchPreview or FindPreviewTicket or RedeemPreview
                or FindProjectFileSession => configuration.Enabled("delivery"),
            UploadPackageCommand or StoreUploadPartCommand or UploadWorkMediaCommand or UploadCollectionCoverCommand or StartVersionCommand =>
                configuration.Enabled("publishing") && configuration.Enabled("processing"),
            CreateWorkCommand or UpdateWorkCommand or ActivateReleaseCommand or UpdateReleaseDetailsCommand
                or UpdateWorkMediaCommand or ReorderWorkMediaCommand or SaveBoardCommand or SaveAchievementsCommand
                or CreateShareInvitationCommand or RenewShareInvitationCommand or AcceptShareInvitationCommand
                or SetPublicationCommand { Published: true } or ChangePreview { Action: PreviewChange.Create or PreviewChange.Revise }
                or ChangePreview { Action: PreviewChange.Publish, RevisionId: not null } => configuration.Enabled("publishing"),
            _ => true
        };
        if (!allowed || request is CreateWorkCommand { InitialDraft: not null } && !configuration.Enabled("authoring")) throw Unavailable();
        if (request is CreateWorkCommand && !configuration.Enabled("processing")) throw Unavailable();
        return await next(cancellationToken);
    }

    /// <summary>What this instance doesn't offer doesn't exist here.</summary>
    private static RuleException Unavailable() => new(StatusCodes.Status404NotFound);
}
