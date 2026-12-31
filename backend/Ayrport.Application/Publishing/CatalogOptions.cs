namespace Ayrport.Application.Publishing;

/// <summary>What the operator set under <c>Catalog</c>: the labels that titles are sorted by.</summary>
public sealed class CatalogOptions(CatalogLabels? labels = null)
{
    public CatalogLabels Labels { get; } = labels ?? new CatalogLabels();
}
