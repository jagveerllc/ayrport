using Ayrport.Application.Common;
using Ayrport.Application.Publishing;

namespace Ayrport.Api.Startup;

/// <summary><c>Catalog:*</c>: the labels that sort this instance's titles.</summary>
public static class CatalogSettings
{
    public static CatalogOptions Read(IConfiguration configuration)
    {
        return new CatalogOptions(new CatalogLabels(configuration.GetSection("Catalog:Labels")
            .Get<LabelType[]>(options => options.ErrorOnUnknownConfiguration = true)));
    }
}
