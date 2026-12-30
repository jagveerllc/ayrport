using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;

namespace Ayrport.Tests.TestSupport;

/// <summary>
/// An assistant connected to a server with a database, storage and the real processor, and a visitor who isn't signed in.
/// </summary>
public abstract class ConnectorWorkshop : IAsyncLifetime
{
    protected const string Drawing = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1200 800"><rect width="1200" height="800" fill="#123"/></svg>""";
    protected readonly ConnectorApi api;
    protected readonly DirectoryInfo storage = Directory.CreateTempSubdirectory("ayrport-saves-");
    private TemporaryDatabase database = null!;
    private AyrportApiFactory app = null!;
    private HttpClient http = null!;
    protected HttpClient visitor = null!;
    protected McpClient mcp = null!;

    protected ConnectorWorkshop() => api = Connect();

    protected virtual ConnectorApi Connect() => new();

    public async Task InitializeAsync()
    {
        if (!PostgresFactAttribute.IsConfigured) return;
        database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        app = api.Server(database.ConnectionString, storage.FullName);
        (http, visitor) = (app.CreateClient(), app.CreateClient());
        mcp = await ConnectorApi.ConnectAsync(http);
        await DbAsync(db => db.KnowAsync(ConnectorApi.Team));
    }

    public async Task DisposeAsync()
    {
        if (app is not null)
        {
            await mcp.DisposeAsync();
            await app.DisposeAsync();
            await database.DisposeAsync();
        }
        storage.Delete(recursive: true);
    }

    protected Task<JsonElement> Call(string tool, object args) => ConnectorApi.CallAsync(mcp, tool, args);

    protected async Task DbAsync(Func<AyrportDbContext, Task> action)
    {
        await using var scope = app.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<AyrportDbContext>());
    }

    protected async Task<int> CountAsync<T>(Func<AyrportDbContext, IQueryable<T>> rows)
    {
        var count = 0;
        await DbAsync(async db => count = await rows(db).CountAsync());
        return count;
    }

    /// <summary>The workers of a server, until the version is ready or failed.</summary>
    protected async Task<JsonElement> CheckedAsync(JsonElement saved)
    {
        var asked = new { titleId = saved.GetProperty("titleId").GetGuid(), uploadId = saved.GetProperty("uploadId").GetGuid() };
        BackgroundService[] workers =
        [
            ActivatorUtilities.CreateInstance<LocalProcessingWorker>(app.Services),
            ActivatorUtilities.CreateInstance<AudioProcessing>(app.Services),
            ActivatorUtilities.CreateInstance<PendingWorkProcessing>(app.Services)
        ];
        foreach (var worker in workers) await worker.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            while (true)
            {
                var status = await Call("ayrport_upload_status", asked);
                if (status.GetProperty("status").GetString() is "Ready" or "Failed") return status;
                await Task.Delay(500, timeout.Token);
            }
        }
        finally
        {
            foreach (var worker in workers)
            {
                await worker.StopAsync(default);
                worker.Dispose();
            }
        }
    }

    protected async Task<JsonElement> ReadyAsync(JsonElement saved)
    {
        var status = await CheckedAsync(saved);
        Assert.True(status.GetProperty("status").GetString() == "Ready", status.GetRawText());
        return status;
    }

    protected async Task<JsonElement> PublishAsync(JsonElement ready)
    {
        var titleId = ready.GetProperty("titleId").GetGuid();
        var title = (await Call("ayrport_title", new { titleId })).GetProperty("title");
        return await Call("ayrport_publish", new
        {
            titleId, stateToken = title.GetProperty("stateToken").GetString(), releaseId = ready.GetProperty("releaseId").GetGuid(),
            audience = "Public"
        });
    }

    protected static string Link(JsonElement saved)
    {
        var upload = saved.GetProperty("upload");
        var key = upload.GetProperty("key").GetString()!;
        Assert.Equal($"{ConnectorApi.Origin}/send#{key}", upload.GetProperty("page").GetString());
        Assert.Equal(ConnectorApi.Origin + "/api/upload-links", upload.GetProperty("address").GetString());
        return key;
    }

    /// <summary>From another site and without a sign-in, as the box in a chat asks.</summary>
    protected async Task<HttpResponseMessage> SendAsync(string link, int? index = null, byte[]? file = null)
    {
        using var request = new HttpRequestMessage(file is null ? HttpMethod.Get : HttpMethod.Post,
            "/api/upload-links" + (index is null ? "" : $"/files/{index}"));
        request.Headers.Add("X-Upload-Link", link);
        request.Headers.Add("Origin", "https://box.chat.example");
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        if (file is not null) request.Content = new ByteArrayContent(file);
        var response = await visitor.SendAsync(request);
        Assert.Equal("*", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.DoesNotContain("Set-Cookie", response.Headers.Select(header => header.Key));
        return response;
    }

    protected async Task<JsonElement> SentAsync(string link, int index, byte[] file)
    {
        using var response = await SendAsync(link, index, file);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    protected static object ChatFile(string name) => new
    {
        download_url = $"https://files.oaiusercontent.com/{name}?sig=secret", file_id = name, mime_type = "application/octet-stream", file_name = name
    };
}
