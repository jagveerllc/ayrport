using Ayrport.Api.Delivery;
using Ayrport.Api.Remixes;
using Ayrport.Api.Storage;
using Ayrport.Application.Asks;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Ai;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Startup;

/// <summary>Ayrport's own part of <c>GET /api/config</c>. Anyone can read it.</summary>
/// <param name="Catalog">What people can do here with titles, and the labels that sort them.</param>
/// <param name="WorkLibraries">Addresses of public files that most works start with, such as their engine.</param>
/// <param name="ProjectsEnabled">Whether editors may work with private work projects.</param>
/// <param name="StudioMediaEnabled">Whether the workspace has private media tools.</param>
/// <param name="RemixesEnabled">Allow new offers and copies. Existing credit survives disabling offers.</param>
/// <param name="ArtifactStudioEnabled">Whether private projects can be built and played on this instance.</param>
/// <param name="ManagedBuilds">An isolated build gateway is configured for Web and Godot recipes.</param>
/// <param name="Ai">The AI models that people can choose. Null: nothing here uses AI.</param>
public sealed record WebSettings(CatalogAccess Catalog, IReadOnlyList<string> WorkLibraries, bool ProjectsEnabled, bool StudioMediaEnabled, bool RemixesEnabled = false,
    bool ArtifactStudioEnabled = false, bool ManagedBuilds = false, AiSettings? Ai = null)
{
    public static WebSettings Read(IServiceProvider services)
    {
        var instance = services.GetRequiredService<InstanceConfiguration>();
        var catalog = services.GetRequiredService<CatalogOptions>();
        var uploads = instance.Enabled("processing") &&
            services.GetRequiredService<IOptions<ProcessingOptions>>().Value.PublishingAvailable;

        var readable = instance.Enabled("delivery");
        return new WebSettings(
            new CatalogAccess(readable, readable && instance.Enabled("discovery"), instance.Enabled("publishing") && uploads,
                catalog.Labels.Types),
            readable ? services.GetRequiredService<WorkDeliverySettings>().LibrariesAhead : [],
            services.GetRequiredService<ProjectOptions>().Enabled,
            services.GetRequiredService<StudioMediaOptions>().Enabled,
            services.GetRequiredService<IOptionsMonitor<RemixOptions>>().CurrentValue.Enabled &&
            instance.Enabled("publishing") && instance.Enabled("discovery") && instance.Enabled("delivery"),
            services.GetRequiredService<ProjectOptions>().Enabled && instance.Enabled("authoring") &&
            instance.Enabled("publishing") && uploads && readable,
            instance.Enabled("authoring") && services.GetRequiredService<BuildGateway>().Enabled,
            services.GetRequiredService<ProjectOptions>().Enabled && services.GetRequiredService<AiModels>() is { Enabled: true } models
                ? new(models.Offered, services.GetRequiredService<AskPrices>().Of(AskKind.Plan)) : null);
    }
}

/// <summary>What the shared list of AI models reads.</summary>
/// <param name="Plan">What the first request about a new idea costs with each model, for the button that sends it.</param>
public sealed record AiSettings(IReadOnlyList<AiModel> Models, IReadOnlyList<AskPrice> Plan);

public sealed record CatalogAccess(bool Readable, bool Discoverable, bool Publishable, IReadOnlyList<LabelType> Labels);
