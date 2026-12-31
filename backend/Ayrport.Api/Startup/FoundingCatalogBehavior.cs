using Ayrport.Application.Access;
using Ayrport.Application.Discussion;
using Ayrport.Application.Previews;
using Ayrport.Application.WorkServices;
using Ayrport.Application.Jams;
using Ayrport.Application.Media;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using Ayrport.Application.Sharing;
using Ayrport.Application.Works;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Api.Startup;

/// <summary>
/// Apply before request validation, including nested commands from MCP, upload completion and bulk restore.
/// Withdrawal, deletion, revocation, reporting and personal data exports retain their existing ownership checks.
/// </summary>
internal sealed class FoundingCatalogBehavior<TRequest, TResponse>(FoundingCatalogOptions policy, IHttpContextAccessor http)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        if (!policy.Enabled) return next(cancellationToken);
        var agent = http.HttpContext?.User.AgentId();
        bool Publishes(string? subject, string workspace) => policy.Allows(subject, workspace, agent);

        var allowed = request switch
        {
            // Sources remain private. Publishing a copy still goes through the destination's checks.
            ListWorkspaceAssets or ReadWorkspaceAsset or DeleteWorkspaceAsset => true,
            ReserveWorkspaceAsset x => policy.Serves(x.WorkspaceId),
            StoreWorkspaceAsset x => policy.Serves(x.WorkspaceId),
            CreateWorkCommand x => Publishes(x.Subject, x.WorkspaceId),
            UpdateWorkCommand x => Publishes(x.Subject, x.WorkspaceId),
            SetPublicationCommand { Published: true } x => Publishes(x.Subject, x.WorkspaceId),
            RestorePublicationsCommand x => Publishes(x.Subject, x.WorkspaceId),
            UploadPackageCommand x => Publishes(x.Subject, x.WorkspaceId),
            StoreUploadPartCommand x => Publishes(x.Subject, x.WorkspaceId),
            ActivateReleaseCommand { ReleaseId: not null } x => Publishes(x.Subject, x.WorkspaceId),
            UpdateReleaseDetailsCommand x => Publishes(x.Subject, x.WorkspaceId),
            UploadWorkMediaCommand x => Publishes(x.Subject, x.WorkspaceId),
            UpdateWorkMediaCommand x => Publishes(x.Subject, x.WorkspaceId),
            ReorderWorkMediaCommand x => Publishes(x.Subject, x.WorkspaceId),
            SaveBoardCommand x => Publishes(x.Subject, x.WorkspaceId),
            SaveAchievementsCommand x => Publishes(x.Subject, x.WorkspaceId),
            StartVersionCommand x => Publishes(x.Subject, x.WorkspaceId),
            SuggestDraftEditsCommand x => Publishes(x.Subject, x.WorkspaceId),
            ChangePreview { Action: PreviewChange.Create or PreviewChange.Revise } x => Publishes(x.Subject, x.WorkspaceId),
            ChangePreview { Action: PreviewChange.Publish, RevisionId: not null } x => Publishes(x.Subject, x.WorkspaceId),
            CreateShareInvitationCommand x => Publishes(x.Caller.Subject, x.WorkspaceId),
            RenewShareInvitationCommand x => Publishes(x.Caller, x.WorkspaceId),
            UploadCollectionCoverCommand x => policy.Allows(x.Subject, null, agent),
            SaveCollectionCommand { Visibility: not CollectionVisibility.Private } x => policy.Allows(x.Subject, null, agent),

            // No unreviewed public participation during the curated release. Private saves still work.
            // A bearer upload link cannot prove who is supplying the bytes, even for an approved draft.
            FindVersionByLinkQuery or ChangeDiscussionCommand { Action: PostComment or LikeComment or
                HideComment { Hidden: false } or EnableDiscussion { Enabled: true } } or
            SetMyPlayerNameCommand { Shown: true } or SubmitScoreCommand or GetLeaderboardQuery or
            CreateRoomCommand or JoinRoomCommand or SendRoomMessageCommand or CreateSocketTicketCommand or
            OpenRoomSocketCommand or ReadRoomCommand or
            ListJamsQuery or GetJamQuery or GetJamHeadQuery or SaveJamCommand or EnterJamCommand or VoteInJamCommand or
            ListManagedJams or ManageJam { Action: "create" or "edit" } => false,
            _ => true
        };
        if (!allowed) throw new RuleException(StatusCodes.Status404NotFound);
        return next(cancellationToken);
    }
}
