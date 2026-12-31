using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

public sealed class ExploreFeedTests
{
    [Fact]
    public async Task Retired_catalog_switches_cannot_register_legacy_explore_routes()
    {
        await using var api = new AyrportApiFactory(new()
        {
            ["Catalog:EnabledKinds:0"] = "game", ["Catalog:EnabledKinds:1"] = "story",
            ["Catalog:EnabledKinds:2"] = "poem", ["Catalog:EnabledKinds:3"] = "image", ["Catalog:EnabledKinds:4"] = "track",
            ["Stories:Reading"] = "true", ["Stories:Discovery"] = "true", ["Stories:Excerpts"] = "true"
        });
        using var client = api.CreateClient();
        var routes = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(endpoint => endpoint.RoutePattern.RawText).ToArray();
        Assert.Contains("/api/games/{gameId:guid}/gamelets", routes);
        Assert.Contains("/api/games/{gameId:guid}/gamelets/{gameletId:guid}/launch", routes);
        Assert.DoesNotContain("/api/works/{gameId:guid}/cards", routes);
        Assert.DoesNotContain(routes, route => route?.Contains("/excerpts", StringComparison.Ordinal) == true);
    }
}

internal static class PreviewFixtures
{
    internal static void AddPreviews(AyrportDbContext db, GameReleaseRecord release, ArtifactProfile profile)
    {
        release.ArtifactJson = profile.ToJson();
        var files = profile.Previews.Select(p => new ProcessedFile($"previews/{p.Slug}/index.html", 5, new string('a', 64))).ToList();
        db.ReleaseFiles.AddRange(files.Select(f => new ReleaseFileRecord
        {
            ReleaseId = release.Id, Path = f.Path, Bytes = f.Bytes, Sha256 = f.Sha256
        }));
        var package = new ProcessedPackage("index.html", release.Sha256, files, files.Sum(f => f.Bytes));
        db.Set<ReleaseGameletRecord>().AddRange(new PackageDeclarations(profile).Samples.Select((d, i) =>
            ReleaseGameletRecord.From(release.Id, d, i, package)));
    }
}
