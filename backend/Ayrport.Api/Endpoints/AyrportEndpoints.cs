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
            const string root = "/api/workspaces/{workspaceId}/works/{artifactId}";
            var config = Startup.WebSettings.Read(http.RequestServices);
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new
            {
                version = 1, file = Ayrport.Format.AyrFile.MediaType,
                projectFormat = "artifact-v1", studio = config.ArtifactStudioEnabled,
                managedBuilds = config.ArtifactStudioEnabled && config.ManagedBuilds,
                operations = new
                {
                    metadata = root, draft = root + "/draft", test = root + "/builds", compile = root + "/builds/compile",
                    make = root + "/versions", upload = "/api/workspaces/{workspaceId}/uploads",
                    parts = "/api/workspaces/{workspaceId}/upload-parts",
                    complete = "/api/workspaces/{workspaceId}/upload-parts/complete",
                    review = root + "/releases", source = root + "/releases/{releaseId}/source",
                    activate = root + "/active-release", open = "/artifacts/{artifactId}/open"
                }
            });
        }).AllowAnonymous();
        WorkListEndpoints.Map(app);
        CollectionEndpoints.Map(app);
        PageEndpoints.Map(app);
        NotificationEndpoints.Map(app);
        JamEndpoints.Map(app);
        app.MapWorkspaceEndpoints();
        app.MapWorkEndpoints();
        app.MapNoticeEndpoints();
        DraftEndpoints.Map(app);
        Ayrport.Api.Delivery.ArtifactTests.Map(app);
        WorkspaceAssetEndpoints.Map(app);
        app.MapPreviewEndpoints();
        app.MapDiscussionEndpoints();
        app.MapPublicationEndpoints();
        app.MapCreatorSales();
        OperatorDelivery.Map(app);
        app.MapReleaseActivationEndpoints();
        app.MapWorkServicesEndpoints();
        app.MapWorkDeliveryEndpoints();
        app.MapDownloadEndpoints();
        app.MapPeopleSharingEndpoints();
        app.MapWorkReleaseEndpoints();
        app.MapPlayerDataEndpoints();
        app.MapWorkspaceUsageEndpoints();
        app.MapUploadEndpoints();
        app.MapUploadLinkEndpoints();
        app.MapWorkMediaEndpoints();
        app.MapRetentionEndpoints();
        app.MapPlayEndpoints();
        app.MapWorkBoardEndpoints();
        app.MapPlayerNameEndpoints();
    }
}
