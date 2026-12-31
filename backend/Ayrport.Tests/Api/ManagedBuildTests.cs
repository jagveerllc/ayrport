using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Delivery;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

public sealed class ManagedBuildTests
{
    [Theory]
    [InlineData("https://builds.example/v1/", true)]
    [InlineData("https://user@builds.example/", false)]
    [InlineData("http://builds.example/", false)]
    [InlineData("https://builds.example/jobs", false)]
    [InlineData("https://builds.example/jobs/?target=other", false)]
    public void Only_a_fixed_authenticated_gateway_can_receive_sources(string url, bool allowed)
    {
        var config = new ConfigurationManager { ["ArtifactBuilds:Gateway"] = url };
        Assert.False(BuildGateway.Address(config) is not null);
        config["ArtifactBuilds:Token"] = "test";
        Assert.Equal(allowed, BuildGateway.Address(config) is not null);
    }

    /// <summary>A builder gets what the work is made of, never what the last build made: that would come back as if it were written.</summary>
    [Fact]
    public void A_build_starts_from_the_source_and_from_what_somebody_wrote_beside_it()
    {
        const string source = """{ "kind": "godot", "ayrport.org:build": { "files": ["index.html", "index.pck"] } }""";
        var project = JsonSerializer.SerializeToElement(new
        {
            files = new[] { "ayr.json", "about/cover.webp", "index.html", "index.pck", "source/source.json", "source/project.godot", "source/ayr.json", "source/scenes/main.tscn", "scenes/main.tscn" }
                .Select(path => new { path, text = path == "source/source.json" ? source : path })
        });
        var input = ManagedBuild.Input(project, WorkProject.Build(project)!).ToDictionary(file => file.Name, file => file.File.GetProperty("text").GetString());
        Assert.Equal(["about/cover.webp", "ayr.json", "project.godot", "scenes/main.tscn"], input.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("ayr.json", "source/scenes/main.tscn"), (input["ayr.json"], input["scenes/main.tscn"]));
    }

    /// <summary>The builder works on when somebody goes away, and so does their turn.</summary>
    [PostgresFact]
    public async Task A_build_stays_its_persons_turn_until_the_builder_answers_also_when_they_leave()
    {
        await using var api = await WorkMediaApi.StartAsync(projects: true);
        var title = $"/api/workspaces/{api.WorkspaceId}/works/{await api.CreateWorkAsync(WorkAudience.Team, published: false)}";
        var builder = new Builder();
        await using var factory = api.KeyServer(new()
        {
            ["Projects:Enabled"] = "true", ["ArtifactBuilds:Gateway"] = "https://builds.example/", ["ArtifactBuilds:Token"] = "test"
        });
        await using var server = factory.WithWebHostBuilder(host => host.UseTestSubject(WorkMediaApi.Owner).ConfigureTestServices(services =>
            services.AddHttpClient(BuildGateway.Client).ConfigurePrimaryHttpMessageHandler(() => builder)));
        using var client = server.CreateClient();
        using var save = new HttpRequestMessage(HttpMethod.Put, title + "/draft")
        {
            Content = JsonContent.Create(new
            {
                content = new
                {
                    files = new[]
                    {
                        new { path = "ayr.json", text = "{}" }, new { path = "source/index.html", text = "<h1>Tide</h1>" },
                        new { path = "source/source.json", text = """{ "kind": "ayrport.org:vite" }""" }
                    }
                },
                files = Array.Empty<string>()
            })
        };
        save.Headers.Add("If-Ayrport-Release-Revision", "1");
        using var saved = await client.SendAsync(save);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var draft = new { revision = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetGuid(), releaseRevision = "1" };
        Task<HttpResponseMessage> BuildAsync(CancellationToken ct = default) => client.PostAsJsonAsync(title + "/builds/compile", draft, ct);

        using var page = new CancellationTokenSource();
        var left = BuildAsync(page.Token);
        await builder.Started.Task.WaitAsync(TimeSpan.FromSeconds(30)); 
        await page.CancelAsync();
        await Task.Delay(200);
        Assert.False(builder.HungUp);
        using (var refused = await BuildAsync())
        {
            await TeamPeople.AssertProblemAsync(refused, HttpStatusCode.TooManyRequests, "build-busy");
            Assert.Contains("already", await refused.Content.ReadAsStringAsync());
        }

        builder.Answer.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => left);
        for (var tries = 0; ; tries++)
        {
            using var next = await BuildAsync();
            if (next.StatusCode == HttpStatusCode.OK) break;
            Assert.True(tries < 50, await next.Content.ReadAsStringAsync());
            await Task.Delay(100);
        }
    }

    private sealed class Builder : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool HungUp { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Started.TrySetResult();
            try { await Answer.Task.WaitAsync(ct); }
            catch (OperationCanceledException)
            {
                HungUp = true;
                throw;
            }
            var content = new ByteArrayContent([1, 2, 3]);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            return new(HttpStatusCode.OK) { Content = content };
        }
    }
}
