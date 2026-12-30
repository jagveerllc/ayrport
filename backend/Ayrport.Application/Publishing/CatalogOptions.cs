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
        var configured = kinds ?? [PublicationKinds.Game];
        if (configured.Length == 0 || configured.Any(k => !Known(k)) ||
            configured.Distinct().Count() != configured.Length)
            throw new InvalidOperationException("Catalog:EnabledKinds must contain distinct, supported publication kinds.");
        // Deployments may still contain retired switches. They never register a reader or writer.
        EnabledKinds = [.. configured.Where(kind => kind == PublicationKinds.Game)];
    }

    public bool Enabled(string kind) => EnabledKinds.Contains(kind, StringComparer.Ordinal);

    public bool Discoverable(string kind, StoryOptions stories) =>
        Enabled(kind);
}
