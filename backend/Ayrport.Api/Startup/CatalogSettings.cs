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

/// <summary>
/// <c>Stories:*</c>. Every combination is allowed, because an operator turns reading or uploads off without touching
/// the rest, but an unknown name stops startup: a misspelled switch would otherwise look like one that is off.
/// </summary>
public static class StorySettings
{
    public static StoryOptions Read(IConfiguration configuration)
    {
        var section = configuration.GetSection("Stories");
        var known = typeof(StoryOptions).GetProperties().Select(p => p.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (section.GetChildren().FirstOrDefault(s => !known.Contains(s.Key)) is { } unknown)
            throw new InvalidOperationException($"{unknown.Path} is not a setting. Use one of: " +
                string.Join(", ", known.Order(StringComparer.Ordinal)) + ".");
        return section.Get<StoryOptions>() ?? new StoryOptions();
    }
}
