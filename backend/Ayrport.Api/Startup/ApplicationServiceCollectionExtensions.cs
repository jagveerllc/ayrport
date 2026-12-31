using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Ai;
using Jagveer.Platform.Runtime.Handlers;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.Extensions.Options;
using Ayrport.Api.Endpoints;
using Ayrport.Api.GameServices;
using Ayrport.Api.Storage;
using Ayrport.Application.Access;
using Ayrport.Application.Activity;
using Ayrport.Application.Ai;
using Ayrport.Application.Common;
using Ayrport.Application.Delivery;
using Ayrport.Application.GameServices;
using Ayrport.Application.Gamelets;
using Ayrport.Application.Jams;
using Ayrport.Application.Media;
using Ayrport.Application.Players;
using Ayrport.Application.Plays;
using Ayrport.Application.Publishing;
using Ayrport.Application.Retention;
using Ayrport.Application.Sharing;
using Ayrport.Application.Works;
using Ayrport.Application.Workspaces;
using Ayrport.Infrastructure.Database;
using Ayrport.Infrastructure.Works;

namespace Ayrport.Api.Startup;

public static class ApplicationServiceCollectionExtensions
{
    /// <summary>
    /// The handlers and validators of Ayrport.Application, and what they use: the stores behind their interfaces (and the
    /// request's unit of work) are Infrastructure's. What the instance turned off is refused before a validator runs.
    /// </summary>
    public static IServiceCollection AddAyrportApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddHttpClient(Ayrport.Api.Delivery.ManagedBuild.Client,
            client => client.Timeout = TimeSpan.FromMinutes(4)).ConfigurePrimaryHttpMessageHandler(() =>
                new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        services.AddOptions<FoundingCatalogOptions>().Bind(configuration.GetSection(FoundingCatalogOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<FoundingCatalogOptions>, FoundingCatalogValidator>();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<FoundingCatalogOptions>>().Value);
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(FoundingCatalogBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(InstanceFeatureBehavior<,>));
        services.AddHandlers(typeof(IUnitOfWork).Assembly);

        services.AddOptions<OperatorOptions>().Bind(configuration.GetSection(OperatorOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<OperatorOptions>, OperatorOptionsValidator>();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<OperatorOptions>>().Value);
        services.AddOptions<AdministrationOptions>().Bind(configuration.GetSection(AdministrationOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<AdministrationOptions>, AdministrationOptionsValidator>();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<AdministrationOptions>>().Value);
        services.AddScoped<IAdministrationDelegation, AdministrationEndpoints.SignedRequest>();
        services.AddScoped<AdministrationAccess>();
        services.AddSingleton<JamManagers>();
        services.AddScoped<IAdministrationReceipts, AdministrationReceipts>();
        services.AddScoped<IJamAdministration, JamAdministration>();
        services.AddScoped<ITitleSelections, TitleSelections>();
        services.AddScoped<SelectionEligibility>();
        services.AddSingleton(CatalogSettings.Read(configuration));
        services.AddSingleton(new ExploreOptions(configuration.GetValue<bool>("Explore:DisableWarmup")));
        services.AddHttpContextAccessor();
        services.AddScoped(provider =>
        {
            var http = provider.GetRequiredService<IHttpContextAccessor>();
            return new TitleReader(() => http.HttpContext?.User.AgentId() is not null);
        });
        services.AddScoped<INoticeConfirmations, NoticeConfirmations>();
        services.AddCreatorSales<TitleDelivery>(configuration);
        services.AddSingleton(new OperatorPasses(configuration.GetSection("Commerce:Resources").Get<Dictionary<string, string>>() ?? []));
        services.AddScoped<ITitleBindings, TitleBindings>();
        services.AddScoped<CreatorMarket>();
        services.AddScoped<TitleSales>();
        services.AddScoped<IGameRepository, GameRepository>();
        services.AddScoped<IGameletStudio, GameletStudioStore>();
        services.AddScoped<IExploreSelector, ShuffledExploreSelector>();
        services.AddScoped<IExploreViewerStore, ExploreViewerStore>();
        services.AddScoped<IFeedTaste, FeedTaste>();
        services.AddScoped<ISeenCards, SeenCards>();
        services.AddDiscussion();
        services.AddScoped<IGameletLaunchStore, GameletLaunchStore>();
        services.AddScoped<IPlayGrantRepository, PlayGrantRepository>();
        services.AddScoped<IWorkspaceDeliveryUsage, WorkspaceDownloads>();
        services.AddScoped<IGameDraftStore, GameDraftStore>();
        services.AddScoped<IGameMediaRepository, GameMediaRepository>();
        services.AddScoped<IGameShareRepository, GameShareRepository>();
        services.AddScoped<IPlayerSaveStore, PlayerSaveStore>();
        services.AddScoped<IPlayerNameStore, PlayerNameStore>();
        services.AddScoped<IPlayerDataEraser, PlayerDataEraser>();
        services.AddScoped<IGameBoardStore, GameBoardStore>();
        services.AddScoped<PlayStatsStore>();
        services.AddScoped<IPlayRecorder>(sp => sp.GetRequiredService<PlayStatsStore>());
        services.AddScoped<IPlayStatsStore>(sp => sp.GetRequiredService<PlayStatsStore>());
        services.AddScoped<IGameLikes, GameLikesStore>();
        services.AddScoped<IFeaturedTitles, FeaturedTitles>();
        services.AddScoped<IJamStore, JamStore>();
        services.AddScoped<INotificationStore, NotificationStore>();
        services.AddScoped<IRetentionStore, RetentionStore>();
        services.AddScoped<IWorkspaceUsageStore, WorkspaceUsageStore>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IStudioGameStore, StudioGameStore>();
        services.AddScoped<IGameRetirement, GameRetirement>();
        services.AddScoped<IGameReleaseStore, GameReleaseStore>();
        services.AddScoped<IGameLiveDetails, GameLiveDetails>();
        services.AddScoped<IGameUploadStore, GameUploadStore>();
        services.AddSingleton<AssemblyScratch>();
        services.AddScoped<IPackageUploadStorage, PackageUploadStorage>();
        services.AddScoped<IGameSaveStore, GameSaveStore>();
        services.AddScoped<GameReadService>();
        services.AddScoped<IGameServiceAccess, GameServiceAccess>();
        services.AddScoped<IGameScoreStore, GameScoreStore>();
        services.AddScoped<IGameAchievementStore, GameAchievementStore>();
        services.AddScoped<IGamePreferencesStore, GamePreferencesStore>();
        services.AddScoped<IGameRoomStore, GameRoomStore>();
        services.AddScoped<ISocketTicketStore, SocketTicketStore>();
        if (!ProcessingOptions.IsWorker(configuration))
        {
            services.AddSingleton<GameRealtimeRelay>();
            services.AddHostedService(sp => sp.GetRequiredService<GameRealtimeRelay>());
        }
        services.AddScoped<GameCatalogService>();
        services.AddScoped<IWorkCatalog, WorkCatalog>();
        services.AddScoped<ICollectionStore, CollectionStore>();
        services.AddScoped<ICollectionCoverStore, CollectionCoverStore>();
        services.AddScoped<CollectionCards>();
        services.AddScoped<IBookmarkStore, BookmarkStore>();
        services.AddScoped<IProjectQuota, ProjectQuota>();
        services.AddScoped<IPendingWorkStore, PendingWorkStore>();
        services.AddScoped<IDraftStore, DraftStore>();
        services.AddScoped<IWorkspaceAssetStore, WorkspaceAssetStore>();
        services.AddScoped<DraftAccess>();
        services.AddSingleton(sp => new ProjectOptions(configuration.GetValue<bool>("Projects:Enabled") &&
            sp.GetRequiredService<CatalogOptions>().Enabled(PublicationKinds.Game)));
        services.AddSingleton(new StudioMediaOptions(configuration.GetValue<bool>("StudioMedia:Enabled")));
        services.AddScoped<IProjectSources, ProjectSources>();
        services.AddOptions<AiLimits>().Bind(configuration.GetSection(AiOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<AiLimits>, AiLimitsValidator>();
        services.AddScoped<IAiCallCounter, AiCallCounter>();
        services.AddScoped<AiRequests>();
        services.AddScoped<WorkFiles>();
        return services;
    }
}
