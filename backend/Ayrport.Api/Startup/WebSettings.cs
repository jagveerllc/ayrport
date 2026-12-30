using Ayrport.Api.Delivery;
using Ayrport.Api.Remixes;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Startup;

/// <summary>Ayrport's own part of <c>GET /api/config</c>. Anyone can read it.</summary>
/// <param name="Catalog">What people can do here with each kind of title, and the labels that sort it.</param>
/// <param name="StoryExcerpts">Whether a story's page shows how it starts.</param>
/// <param name="GameLibraries">Addresses of public files that most games start with, such as their engine.</param>
/// <param name="ProjectsEnabled">Whether editors may work with private game projects.</param>
/// <param name="StudioMediaEnabled">Whether the workspace has private media tools.</param>
/// <param name="RemixesEnabled">Allow new offers and copies. Existing credit survives disabling offers.</param>
/// <param name="ArtifactStudioEnabled">Whether private projects can be built and played on this instance.</param>
/// <param name="ManagedBuilds">An isolated build gateway is configured for Web and Godot recipes.</param>
public sealed record WebSettings(CatalogKinds Catalog, bool StoryExcerpts, IReadOnlyList<string> GameLibraries, bool ProjectsEnabled, bool StudioMediaEnabled, bool RemixesEnabled = false,
    bool ArtifactStudioEnabled = false, bool ManagedBuilds = false)
{
    /// <summary>The features as the web app shows them. Assistants work with games, so without games nobody is asked to connect one.</summary>
    public static InstanceConfiguration Shown(InstanceConfiguration instance, CatalogOptions catalog) =>
        catalog.Enabled(PublicationKinds.Game) ? instance : instance with
        {
            Features = instance.Features.ToDictionary(feature => feature.Key, feature => feature.Value && feature.Key != "connectors")
        };

    public static WebSettings Read(IServiceProvider services)
    {
        var instance = services.GetRequiredService<InstanceConfiguration>();
        var catalog = services.GetRequiredService<CatalogOptions>();
        var stories = services.GetRequiredService<StoryOptions>();
        var uploads = instance.Enabled("processing") &&
            services.GetRequiredService<IOptions<ProcessingOptions>>().Value.PublishingAvailable;

        var readable = Kinds(kind => instance.Enabled("delivery") && (kind != "story" || stories.Reading));
        return new WebSettings(
            new CatalogKinds(catalog.EnabledKinds, readable,
                [.. readable.Where(kind => instance.Enabled("discovery") && catalog.Discoverable(kind, stories))],
                // A poem is written here, so it needs no processor.
                Kinds(kind => instance.Enabled("publishing") && (kind == "poem" || uploads && (kind != "story" || stories.Uploads))),
                catalog.EnabledKinds.ToDictionary(kind => kind, catalog.Labels.Of)),
            readable.Contains("story") && stories.Excerpts,
            readable.Contains("game") ? services.GetRequiredService<GameDeliverySettings>().LibrariesAhead : [],
            services.GetRequiredService<ProjectOptions>().Enabled,
            services.GetRequiredService<StudioMediaOptions>().Enabled,
            services.GetRequiredService<IOptionsMonitor<RemixOptions>>().CurrentValue.Enabled &&
            instance.Enabled("publishing") && instance.Enabled("discovery") && instance.Enabled("delivery"),
            services.GetRequiredService<ProjectOptions>().Enabled && instance.Enabled("authoring") &&
            instance.Enabled("publishing") && uploads && readable.Contains(PublicationKinds.Game),
            instance.Enabled("authoring") && ManagedBuild.Enabled(services.GetRequiredService<IConfiguration>()));

        string[] Kinds(Func<string, bool> can) => [.. catalog.EnabledKinds.Where(can)];
    }
}

public sealed record CatalogKinds(string[] EnabledKinds, string[] Readable, string[] Discoverable, string[] Publishable,
    IReadOnlyDictionary<string, IReadOnlyList<LabelType>> Labels);
