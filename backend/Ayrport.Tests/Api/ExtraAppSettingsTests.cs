using System.Text.Json;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;

namespace Ayrport.Tests.Api;

/// <summary>
/// <c>config/appsettings.extra.json</c> under the content root (the Helm chart's <c>config.extraAppSettings</c>) is
/// optional, is read at startup, and its settings are validated like any other.
/// </summary>
public sealed class ExtraAppSettingsTests : IDisposable
{
    private readonly string contentRoot = Directory.CreateTempSubdirectory("ayrport-extra-settings-").FullName;

    public void Dispose() => Directory.Delete(contentRoot, recursive: true);

    [Fact]
    public async Task Settings_in_the_extra_file_reach_the_app()
    {
        WriteExtraSettings("""{ "Links": { "documentation": "https://docs.example.test/ayrport" } }""");
        await using var factory = new AyrportApiFactory(configure: builder => builder.UseContentRoot(contentRoot));

        using var response = await factory.CreateClient().GetAsync("/api/config");
        response.EnsureSuccessStatusCode();
        using var config = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal("https://docs.example.test/ayrport",
            config.RootElement.GetProperty("customization").GetProperty("links").GetProperty("documentation").GetString());
    }

    [Fact]
    public async Task An_invalid_setting_in_the_extra_file_refuses_startup()
    {
        WriteExtraSettings("""{ "Links": { "documentation": "docs.example.test" } }""");
        await using var factory = new AyrportApiFactory(configure: builder => builder.UseContentRoot(contentRoot));

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("Links:documentation", error.ToString());
    }

    [Fact]
    public async Task Without_the_extra_file_the_app_starts_with_its_defaults()
    {
        await using var factory = new AyrportApiFactory(configure: builder => builder.UseContentRoot(contentRoot));

        using var response = await factory.CreateClient().GetAsync("/api/config");
        response.EnsureSuccessStatusCode();
        using var config = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.False(config.RootElement.GetProperty("customization").GetProperty("links")
            .TryGetProperty("documentation", out _));
    }

    private void WriteExtraSettings(string json)
    {
        Directory.CreateDirectory(Path.Combine(contentRoot, "config"));
        File.WriteAllText(Path.Combine(contentRoot, "config", "appsettings.extra.json"), json);
    }
}
