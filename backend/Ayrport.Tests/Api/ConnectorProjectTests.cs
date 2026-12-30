using Ayrport.Tests.TestSupport;
using ModelContextProtocol.Client;
using static Ayrport.Tests.TestSupport.ConnectorApi;

namespace Ayrport.Tests.Api;

public sealed class ConnectorProjectTests : ConnectorWorkshop
{
    private static object Project(string text) => new
    {
        kit = "artifact-v1", recipe = "static-v1",
        files = new[] { new { path = "index.html", text } }
    };

    [PostgresFact]
    public async Task Project_scope_is_explicit_and_preview_and_update_are_bound_to_the_saved_revision()
    {
        var context = (await Call("ayrport_context", new { })).GetProperty("artifact");
        Assert.Equal(3, context.GetProperty("releaseSchema").GetInt32());
        Assert.False(context.GetProperty("canEditProject").GetBoolean());
        var create = new { title = "Tide", requestId = Guid.NewGuid(), project = Project("<p>Morning</p>") };
        await RefusalAsync(mcp, "ayrport_create_project", create);
        api.Scopes = "ayrport.read ayrport.project";
        await RefusalAsync(mcp, "ayrport_create_project", create);
        api.Scopes += " ayrport.write";
        Assert.True((await Call("ayrport_context", new { })).GetProperty("artifact").GetProperty("canEditProject").GetBoolean());
        var titleId = (await Call("ayrport_create_project", create)).GetProperty("titleId").GetGuid();
        Assert.Equal(titleId, (await Call("ayrport_create_project", create)).GetProperty("titleId").GetGuid());
        var source = await Call("ayrport_read_project", new { titleId });
        var revision = source.GetProperty("revision").GetGuid();
        var releaseRevision = source.GetProperty("releaseRevision").GetString();
        var preview = new { titleId, revision, releaseRevision };
        var ready = await Call("ayrport_prepare_preview", preview);
        Assert.Contains($"/edit?revision={revision}", ready.GetProperty("url").GetString());
        Assert.DoesNotContain("ticket", ready.GetRawText());
        var update = new { titleId, revision, releaseRevision, project = Project("<p>Evening</p>") };
        var saved = await Call("ayrport_save_project", update);
        Assert.NotEqual(revision, saved.GetProperty("revision").GetGuid());
        Assert.Contains("draft-conflict", await RefusalAsync(mcp, "ayrport_save_project", update));
        Assert.Contains("draft-conflict", await RefusalAsync(mcp, "ayrport_prepare_preview", preview));
        Assert.Equal(0, await CountAsync(db => db.GameReleases));
        Assert.Equal(0, await CountAsync(db => db.ArtifactTests));
        api.Scopes = "ayrport.read ayrport.write ayrport.publish";
        await RefusalAsync(mcp, "ayrport_read_project", new { titleId });
        await RefusalAsync(mcp, "ayrport_save_project", update);
    }
}
