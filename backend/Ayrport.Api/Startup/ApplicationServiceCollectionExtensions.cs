using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Ai;
using Jagveer.Platform.Runtime.Handlers;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.Extensions.Options;
using Ayrport.Api.Delivery;
using Ayrport.Api.Endpoints;
using Ayrport.Api.WorkServices;
using Ayrport.Api.Storage;
using Ayrport.Application.Access;
using Ayrport.Application.Activity;
using Ayrport.Application.Ai;
using Ayrport.Application.Asks;
using Ayrport.Application.Common;
using Ayrport.Application.Delivery;
using Ayrport.Application.WorkServices;
using Ayrport.Application.Previews;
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
        services.AddHttpClient(BuildGateway.Client,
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
        services.AddScoped<IWorkRepository, WorkRepository>();
        services.AddScoped<IExploreSelector, ShuffledExploreSelector>();
        services.AddScoped<IExploreViewerStore, ExploreViewerStore>();
        services.AddScoped<IFeedTaste, FeedTaste>();
        services.AddScoped<ISeenCards, SeenCards>();
        services.AddDiscussion();
        services.AddScoped<IPreviewStore, PreviewStore>();
        services.AddScoped<IPlayGrantRepository, PlayGrantRepository>();
        services.AddScoped<IWorkspaceDeliveryUsage, WorkspaceDownloads>();
        services.AddScoped<INewWorkStore, NewWorkStore>();
        services.AddScoped<IWorkMediaRepository, WorkMediaRepository>();
        services.AddScoped<IWorkShareRepository, WorkShareRepository>();
        services.AddScoped<IPlayerSaveStore, PlayerSaveStore>();
        services.AddScoped<IWorkNameStore, WorkNameStore>();
        services.AddScoped<IPlayerDataEraser, PlayerDataEraser>();
        services.AddScoped<PlayStatsStore>();
        services.AddScoped<IPlayRecorder>(sp => sp.GetRequiredService<PlayStatsStore>());
        services.AddScoped<IPlayStatsStore>(sp => sp.GetRequiredService<PlayStatsStore>());
        services.AddScoped<IWorkLikes, WorkLikesStore>();
        services.AddScoped<IFeaturedTitles, FeaturedTitles>();
        services.AddScoped<IJamStore, JamStore>();
        services.AddScoped<INotificationStore, NotificationStore>();
        services.AddScoped<IRetentionStore, RetentionStore>();
        services.AddScoped<IWorkspaceUsageStore, WorkspaceUsageStore>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IStudioWorkStore, StudioWorkStore>();
        services.AddScoped<IWorkRetirement, WorkRetirement>();
        services.AddScoped<IWorkReleaseStore, WorkReleaseStore>();
        services.AddScoped<IWorkUploadStore, WorkUploadStore>();
        services.AddSingleton<AssemblyScratch>();
        services.AddScoped<IPackageUploadStorage, PackageUploadStorage>();
        services.AddScoped<IWorkSaveStore, WorkSaveStore>();
        services.AddScoped<WorkReadService>();
        services.AddScoped<IWorkServiceAccess, WorkServiceAccess>();
        services.AddScoped<WorkScoreStore>();
        services.AddScoped<IWorkScoreStore>(sp => sp.GetRequiredService<WorkScoreStore>());
        services.AddScoped<IWorkBoardStore>(sp => sp.GetRequiredService<WorkScoreStore>());
        services.AddScoped<IWorkAchievementStore, WorkAchievementStore>();
        services.AddScoped<IWorkSettingsStore, WorkSettingsStore>();
        services.AddScoped<IWorkRoomStore, WorkRoomStore>();
        services.AddScoped<ISocketTicketStore, SocketTicketStore>();
        if (!ProcessingOptions.IsWorker(configuration))
        {
            services.AddSingleton<WorkRealtimeRelay>();
            services.AddHostedService(sp => sp.GetRequiredService<WorkRealtimeRelay>());
            services.AddHostedService(sp => sp.GetRequiredService<AskQueue>());
        }
        services.AddScoped<CatalogService>();
        services.AddScoped<IWorkCatalog, WorkCatalog>();
        services.AddScoped<ICollectionStore, CollectionStore>();
        services.AddScoped<ICollectionCoverStore, CollectionCoverStore>();
        services.AddScoped<CollectionCards>();
        services.AddScoped<IBookmarkStore, BookmarkStore>();
        services.AddScoped<IProjectQuota, ProjectQuota>();
        services.AddScoped<IPendingVersionStore, PendingVersionStore>();
        services.AddScoped<IDraftStore, DraftStore>();
        services.AddScoped<IWorkspaceAssetStore, WorkspaceAssetStore>();
        services.AddScoped<DraftAccess>();
        services.AddScoped<UploadAccess>();
        services.AddSingleton(new ProjectOptions(configuration.GetValue<bool>("Projects:Enabled")));
        services.AddSingleton(new StudioMediaOptions(configuration.GetValue<bool>("StudioMedia:Enabled")));
        services.AddOptions<AiLimits>().Bind(configuration.GetSection(AiOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<AiLimits>, AiLimitsValidator>();
        services.AddScoped<IAiCallCounter, AiCallCounter>();
        services.AddScoped<AiRequests>();
        services.AddSingleton<BuildGateway>();
        services.AddScoped<BuildInput>();
        services.AddScoped<IAskStore, AskStore>();
        services.AddScoped<IWorkPlayer, WorkPlayer>();
        services.AddSingleton<MediaRates>();
        services.AddScoped<MediaModels>();
        services.AddScoped<AskMedia>();
        services.AddScoped<AskRun>();
        services.AddSingleton<AskPrices>();
        services.AddSingleton<AskQueue>();
        services.AddSingleton<IAskQueue>(sp => sp.GetRequiredService<AskQueue>());
        services.AddScoped<VersionFiles>();
        return services;
    }
}
