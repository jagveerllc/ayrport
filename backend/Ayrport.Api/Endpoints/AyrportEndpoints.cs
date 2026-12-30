using Jagveer.Platform.Runtime.Accounts;

namespace Ayrport.Api.Endpoints;

public static class AyrportEndpoints
{
    /// <summary>Every API area.</summary>
    public static void MapAyrportEndpoints(this WebApplication app)
    {
        WorkEndpoints.Map(app);
        CollectionEndpoints.Map(app);
        PageEndpoints.Map(app);
        NotificationEndpoints.Map(app);
        JamEndpoints.Map(app);
        app.MapWorkspaceEndpoints();
        app.MapGameEndpoints();
        app.MapStoryEndpoints();
        app.MapNoticeEndpoints();
        NativeEndpoints.Map(app);
        DraftEndpoints.Map(app);
        Ayrport.Api.Delivery.ArtifactTests.Map(app);
        WorkspaceAssetEndpoints.Map(app);
        AudioEndpoints.Map(app);
        app.MapGameletEndpoints();
        app.MapDiscussionEndpoints();
        app.MapGameletLaunchEndpoints();
        app.MapPublicationEndpoints();
        app.MapCreatorSales();
        OperatorDelivery.Map(app);
        app.MapReleaseActivationEndpoints();
        app.MapGameSaveEndpoints();
        app.MapGameServicesEndpoints();
        app.MapGameDeliveryEndpoints();
        app.MapPeopleSharingEndpoints();
        app.MapGameReleaseEndpoints();
        app.MapPlayerDataEndpoints();
        app.MapWorkspaceUsageEndpoints();
        app.MapUploadEndpoints();
        app.MapUploadLinkEndpoints();
        app.MapGameMediaEndpoints();
        app.MapRetentionEndpoints();
        app.MapPlayEndpoints();
        app.MapGameBoardEndpoints();
        app.MapGameAchievementEndpoints();
        app.MapPlayerNameEndpoints();
    }
}
