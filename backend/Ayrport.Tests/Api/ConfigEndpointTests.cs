using System.Net;
using System.Text.Json;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Api;

/// <summary>
/// Ayrport's own part of <c>GET /api/config</c>, which the web app reads before anything else: what people can do here
/// with each kind of title. The rest is the shared packages'.
/// </summary>
public sealed class ConfigEndpointTests
{
    [Fact]
    public async Task The_web_app_learns_what_it_can_offer_and_nothing_about_the_server()
    {
        const string secret = "upload-bucket-name";
        using var config = await GetConfigAsync(new() { ["Processing:Mode"] = "disabled", ["Storage:UploadBucket"] = secret });
        var root = config.RootElement;
        Assert.Equal(["app", "signIn", "account", "customization", "bugReports", "textOnlyBugReports", "supportAnswersBugReports", "settings"], Names(root));
        Assert.False(root.GetProperty("textOnlyBugReports").GetBoolean());
        Assert.Equal("Ayrport", root.GetProperty("app").GetProperty("name").GetString());
        Assert.Equal("ayrport", root.GetProperty("signIn").GetProperty("clientId").GetString());
        Assert.Equal(["apiKeys", "mcp", "connectors", "publishing", "discovery", "processing", "delivery", "publicAccess", "authoring"],
            Names(root.GetProperty("customization").GetProperty("features")));
        Assert.Equal(["catalog", "loadAhead", "projectsEnabled", "studioMediaEnabled", "remixesEnabled",
            "artifactStudioEnabled", "managedBuilds", "ai"], Names(root.GetProperty("settings")));
        Assert.Equal(JsonValueKind.Null, root.GetProperty("settings").GetProperty("ai").ValueKind);
        Assert.False(root.GetProperty("settings").GetProperty("artifactStudioEnabled").GetBoolean());
        Assert.False(root.GetProperty("settings").GetProperty("managedBuilds").GetBoolean());
        Assert.False(root.GetProperty("settings").GetProperty("projectsEnabled").GetBoolean());
        Assert.False(root.GetProperty("settings").GetProperty("studioMediaEnabled").GetBoolean());
        Assert.False(root.GetProperty("settings").GetProperty("remixesEnabled").GetBoolean());
        Assert.Equal(["readable", "discoverable", "publishable", "labels"], Names(root.GetProperty("settings").GetProperty("catalog")));
        foreach (var hidden in new[] { secret, AyrportApiFactory.UnusedDatabase, TestAccounts.Settings["Accounts:ApiUrl"]!,
                     TestAccounts.Settings["Accounts:ClientSecret"]! })
            Assert.DoesNotContain(hidden, root.GetRawText());
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task The_engine_most_works_share_can_be_loaded_before_the_first_work(string redirect)
    {
        var (engine, loader, older) = (new string('a', 64), new string('b', 64), new string('c', 64));
        var settings = new Dictionary<string, string?>
        {
            ["WorkDelivery:Enabled"] = "true", ["WorkDelivery:RootDomain"] = "games.example.com",
            ["WorkDelivery:Scheme"] = "http", ["WorkDelivery:Port"] = "8080", ["WorkDelivery:RedirectSharedLibraries"] = redirect
        };
        foreach (var (index, (kind, digest)) in new[] { ("wasm", engine), ("javascript", loader), ("wasm", older) }.Index())
        {
            settings[$"WorkDelivery:SharedLibraries:{index}:Name"] = "library-" + index;
            settings[$"WorkDelivery:SharedLibraries:{index}:Kind"] = kind;
            settings[$"WorkDelivery:SharedLibraries:{index}:Sha256"] = digest;
        }
        await using var factory = new AyrportApiFactory(settings, configure: builder => builder.UseTestSubject(null));
        using var client = factory.CreateClient();
        using var config = JsonDocument.Parse(await client.GetStringAsync("/api/config"));
        var address = config.RootElement.GetProperty("settings").GetProperty("loadAhead").GetString();
        if (redirect == "false")
        {
            Assert.Null(address);
            return;
        }
        Assert.Matches("^http://start\\.games\\.example\\.com:8080/__ayr/ahead-[0-9a-f]{12}$", address);
        using var page = await client.GetAsync(address);
        const string libraries = "http://shared.games.example.com:8080/_shared/";
        Assert.Contains($"[\"{libraries}{engine}/library.wasm\",\"{libraries}{loader}/library.js\"]", await page.Content.ReadAsStringAsync());
        Assert.Contains($"; connect-src {libraries}; frame-ancestors http", Assert.Single(page.Headers.GetValues("Content-Security-Policy")));
    }

    [Theory]
    [InlineData("local", true)]
    [InlineData("job", true)]
    [InlineData("disabled", false)]
    public async Task Titles_with_files_can_be_published_where_a_processor_checks_them(string mode, bool publishable)
    {
        using var config = await GetConfigAsync(new() { ["Processing:Mode"] = mode, ["Projects:Enabled"] = "true" });
        Assert.True(Allows(config, "readable"));
        Assert.Equal(publishable, Allows(config, "publishable"));
        Assert.Equal(mode != "disabled", config.RootElement.GetProperty("settings").GetProperty("artifactStudioEnabled").GetBoolean());
    }

    [Fact]
    public async Task Production_defaults_to_the_multimedia_catalog()
    {
        await using var factory = new AyrportApiFactory(AyrportApiFactory.Production(), "Production");
        using var config = JsonDocument.Parse(await factory.CreateClient().GetStringAsync("/api/config"));
        Assert.True(Allows(config, "readable") && Allows(config, "discoverable"));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Managed_builds_require_authoring_and_never_reveal_gateway_credentials(bool authoring, bool available)
    {
        const string gateway = "https://private-builds.example.test/";
        const string token = "private-build-token";
        using var config = await GetConfigAsync(new()
        {
            ["ArtifactBuilds:Gateway"] = gateway, ["ArtifactBuilds:Token"] = token,
            ["Features:authoring"] = authoring.ToString(), ["Projects:Enabled"] = "true", ["Processing:Mode"] = "local"
        });
        var settings = config.RootElement.GetProperty("settings");
        Assert.Equal(available, settings.GetProperty("managedBuilds").GetBoolean());
        Assert.Equal(available, settings.GetProperty("artifactStudioEnabled").GetBoolean());
        Assert.DoesNotContain(gateway, config.RootElement.GetRawText());
        Assert.DoesNotContain(token, config.RootElement.GetRawText());
    }

    [Fact]
    public async Task The_labels_come_in_the_operators_order()
    {
        using var config = await GetConfigAsync(new()
        {
            ["Catalog:Labels:0:Values:0:Names:de"] = "Aktion"
        });
        var labels = config.RootElement.GetProperty("settings").GetProperty("catalog").GetProperty("labels");
        var types = labels.EnumerateArray().ToArray();
        Assert.Equal(["genre", "style", "multiplayer"], types.Select(type => type.GetProperty("key").GetString()));
        Assert.Equal([false, false, true], types.Select(type => type.GetProperty("boolean").GetBoolean()));
        var first = types[0].GetProperty("values")[0];
        Assert.Equal(["key", "name", "names"], Names(first));
        Assert.Equal("Aktion", first.GetProperty("names").GetProperty("de").GetString());
    }

    [Fact]
    public async Task SupportIntakeExposesTextOnlyModeWithoutPrivateCredentials()
    {
        const string origin = "https://private.example.test";
        var key = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        using var config = await GetConfigAsync(new()
        {
            ["AdministrationSupport:Enabled"] = "true",
            ["AdministrationSupport:Origin"] = origin,
            ["AdministrationSupport:ServiceKey"] = key
        });
        var root = config.RootElement;
        Assert.True(root.GetProperty("bugReports").GetBoolean());
        Assert.True(root.GetProperty("textOnlyBugReports").GetBoolean());
        Assert.True(root.GetProperty("supportAnswersBugReports").GetBoolean());
        Assert.DoesNotContain(origin, root.GetRawText());
        Assert.DoesNotContain(key, root.GetRawText());
    }

    private static async Task<JsonDocument> GetConfigAsync(Dictionary<string, string?> settings)
    {
        await using var factory = new AyrportApiFactory(settings, configure: builder => builder.UseTestSubject(null));
        using var response = await factory.CreateClient().GetAsync("/api/config");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static bool Allows(JsonDocument config, string key) =>
        config.RootElement.GetProperty("settings").GetProperty("catalog").GetProperty(key).GetBoolean();

    private static string[] Names(JsonElement element) => [.. element.EnumerateObject().Select(property => property.Name)];
}
