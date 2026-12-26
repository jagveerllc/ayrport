using Ayrport.Api.Startup;
using Ayrport.Application.Publishing;
using Microsoft.Extensions.Configuration;

namespace Ayrport.Tests.TestSupport;

/// <summary>The labels of <c>examples/labels.json</c>, which test hosts have unless a test sets others.</summary>
public static class ExampleLabels
{
    private static readonly IConfiguration File = new ConfigurationBuilder().AddJsonFile(
        Path.Combine(Repository.Root, "examples", "labels.json")).Build();

    public static IEnumerable<KeyValuePair<string, string?>> Settings => File.AsEnumerable().Where(s => s.Value is not null);

    public static CatalogOptions Catalog { get; } = CatalogSettings.Read(File);
}
