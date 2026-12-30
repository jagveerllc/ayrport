using Jagveer.Platform.Runtime.Accounts;

namespace Ayrport.Api.Endpoints;

public static class AyrportEndpoints
{
    /// <summary>Every API area.</summary>
    public static void MapAyrportEndpoints(this WebApplication app)
    {
        // Versioned discovery uses the same authenticated operations as Studio. Templates
        // grant no access and deliberately carry neither title identifiers nor test tickets.
        app.MapGet("/api/artifacts/v1", (HttpContext http) =>
        {
            const string root = "/api/workspaces/{workspaceId}/games/{artifactId}";
            var config = Startup.WebSettings.Read(http.RequestServices);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new
            {
                version = 1, releaseSchema = Application.Publishing.GamePackageManifest.ArtifactSchemaVersion,
                projectFormat = "artifact-v1", studio = config.ArtifactStudioEnabled,
                managedBuilds = config.ArtifactStudioEnabled && config.ManagedBuilds,
                operations = new
                {
                    metadata = root, draft = root + "/draft", test = root + "/builds", compile = root + "/builds/compile",
                    upload = root + "/uploads", complete = root + "/upload-parts/complete",
                    review = root + "/releases", source = root + "/releases/{releaseId}/source",
                    activate = root + "/active-release", open = "/artifacts/{artifactId}/open"
                }
            });
        }).AllowAnonymous();
        WorkEndpoints.Map(app);
        CollectionEndpoints.Map(app);
        PageEndpoints.Map(app);
        NotificationEndpoints.Map(app);
        JamEndpoints.Map(app);
        app.MapWorkspaceEndpoints();
        app.MapGameEndpoints();
        app.MapNoticeEndpoints();
        DraftEndpoints.Map(app);
        Ayrport.Api.Delivery.ArtifactTests.Map(app);
        WorkspaceAssetEndpoints.Map(app);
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
