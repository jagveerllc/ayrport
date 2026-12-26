namespace Ayrport.Application.Publishing;

/// <summary>
/// What the operator set under <c>Catalog</c>: the kinds of titles this instance has, and the labels each kind is sorted by.
/// Story switches further narrow support. Never infer consent to new formats.
/// </summary>
public sealed class CatalogOptions
{
    public static bool Known(string? kind) => kind is "story" or "game" or "poem" or "image" or "track";
    public string[] EnabledKinds { get; }
    public CatalogLabels Labels { get; }

    public CatalogOptions(string[]? kinds = null, CatalogLabels? labels = null)
    {
        Labels = labels ?? new CatalogLabels();
        EnabledKinds = kinds?.ToArray() ?? ["game", "story"];
        if (EnabledKinds.Length == 0 || EnabledKinds.Any(k => !Known(k)) ||
            EnabledKinds.Distinct().Count() != EnabledKinds.Length)
            throw new InvalidOperationException("Catalog:EnabledKinds must contain distinct, supported publication kinds.");
    }

    public bool Enabled(string kind) => EnabledKinds.Contains(kind, StringComparer.Ordinal);

    public bool Discoverable(string kind, StoryOptions stories) =>
        Enabled(kind) && (kind != "story" || (stories.Reading && stories.Discovery));
}
