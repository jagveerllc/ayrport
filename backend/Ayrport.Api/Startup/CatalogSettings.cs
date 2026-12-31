using Ayrport.Application.Common;
using Ayrport.Application.Publishing;

namespace Ayrport.Api.Startup;

/// <summary><c>Catalog:*</c>: which kinds of works this instance accepts, and the labels that sort them.</summary>
public static class CatalogSettings
{
    public static CatalogOptions Read(IConfiguration configuration)
    {
        var kinds = configuration.GetSection("Catalog:EnabledKinds");
        if (kinds.Value is not null && (kinds.Value != "" || !kinds.GetChildren().Any()))
            throw new InvalidOperationException("Use an indexed array for Catalog:EnabledKinds.");
        return new CatalogOptions(kinds.Get<string[]>(), new CatalogLabels(configuration.GetSection("Catalog:Labels")
            .Get<Dictionary<string, LabelType[]>>(options => options.ErrorOnUnknownConfiguration = true)));
    }
}

/// <summary>Preview prefetch is a delivery setting. Older installs may still disable it under Stories.</summary>
public static class ExploreSettings
{
    public static Ayrport.Application.Gamelets.ExploreOptions Read(IConfiguration configuration)
    {
        var retired = configuration.GetSection("Stories");
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Reading", "Discovery", "Uploads", "Excerpts", "DisableWarmup" };
        if (retired.GetChildren().FirstOrDefault(s => !known.Contains(s.Key)) is { } unknown)
            throw new InvalidOperationException($"{unknown.Path} is not a setting.");
        return new(configuration.GetValue<bool?>("Explore:DisableWarmup") ?? retired.GetValue<bool>("DisableWarmup"));
    }
}
