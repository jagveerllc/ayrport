using Ayrport.Tests.TestSupport;
using ModelContextProtocol.Client;
using Microsoft.EntityFrameworkCore;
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
    public async Task An_external_release_needs_explicit_review_of_the_previous_base_before_a_new_save()
    {
        api.Scopes = "ayrport.read ayrport.write ayrport.project";
        var project = Project("<p>Low tide</p>");
        var titleId = (await Call("ayrport_create_project", new { title = "Ferry", requestId = Guid.NewGuid(), project }))
            .GetProperty("titleId").GetGuid();
        await DbAsync(db => db.Database.ExecuteSqlAsync($"""
            -- A draft can still point to a version that retention has removed.
            UPDATE "WorkDrafts" SET "ReleaseId" = {Guid.NewGuid()} WHERE "GameId" = {titleId};
            INSERT INTO "ReleaseRevisions" ("GameId", "Revision") VALUES ({titleId}, 1)
            ON CONFLICT ("GameId") DO UPDATE SET "Revision" = "ReleaseRevisions"."Revision" + 1
            """));
        var source = await Call("ayrport_read_project", new { titleId });
        var revision = source.GetProperty("revision").GetGuid();
        var releaseRevision = source.GetProperty("releaseRevision").GetString();
        var savedAgainst = source.GetProperty("savedAgainst").GetString();
        Assert.NotEqual(savedAgainst, releaseRevision);
        var update = new { titleId, project, revision, releaseRevision };
        Assert.Contains("release-base-changed", await RefusalAsync(mcp, "ayrport_save_project", update));
        await RefusalAsync(mcp, "ayrport_save_project", new { titleId, project, revision, releaseRevision,
            acknowledgeSavedAgainst = releaseRevision });
        await RefusalAsync(mcp, "ayrport_prepare_preview", new { titleId, revision, releaseRevision });
        var approved = new { titleId, project, revision, releaseRevision, acknowledgeSavedAgainst = savedAgainst };
        var saved = await Call("ayrport_save_project", approved);
        Assert.NotEqual(revision, saved.GetProperty("revision").GetGuid());
        await RefusalAsync(mcp, "ayrport_save_project", approved);
        var after = await Call("ayrport_read_project", new { titleId });
        Assert.Equal(releaseRevision, after.GetProperty("savedAgainst").GetString());
    }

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
