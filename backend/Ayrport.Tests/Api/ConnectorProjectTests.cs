using System.Text.Json.Nodes;
using Ayrport.Format;
using Ayrport.Tests.TestSupport;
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
            UPDATE "WorkDrafts" SET "ReleaseId" = {Guid.NewGuid()} WHERE "WorkId" = {titleId};
            INSERT INTO "ReleaseRevisions" ("WorkId", "Revision") VALUES ({titleId}, 1)
            ON CONFLICT ("WorkId") DO UPDATE SET "Revision" = "ReleaseRevisions"."Revision" + 1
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
    public async Task A_project_that_is_too_long_for_an_answer_is_read_in_parts_and_cannot_be_saved_from_them()
    {
        api.Scopes = "ayrport.read ayrport.write ayrport.project";
        var sea = new string('~', 120_000);
        object Files(string text) => new
        {
            kit = "artifact-v1", recipe = "static-v1",
            files = new[] { new { path = "index.html", text = "<p>Low tide</p>" }, new { path = "sea.txt", text } }
        };
        var titleId = (await Call("ayrport_create_project", new { title = "Ferry", requestId = Guid.NewGuid(), project = Files(sea) }))
            .GetProperty("titleId").GetGuid();

        var listed = await Call("ayrport_read_project", new { titleId });
        // The contents list that the project came without was made for it.
        Assert.Equal(["index.html", "sea.txt", "ayr.json"],
            listed.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString()));
        Assert.Contains("in Studio", listed.GetProperty("next").GetString());
        var part = await Call("ayrport_read_project", new { titleId, paths = new[] { "index.html", "sea.txt" } });
        var contents = part.GetProperty("contents");
        Assert.Equal("<p>Low tide</p>", contents[0].GetProperty("text").GetString());
        var rest = await Call("ayrport_read_project",
            new { titleId, paths = new[] { "sea.txt" }, offset = contents[1].GetProperty("nextOffset").GetInt32() });
        Assert.Equal(sea, contents[1].GetProperty("text").GetString() + rest.GetProperty("contents")[0].GetProperty("text").GetString());
        Assert.Contains("no text file tide.txt", await RefusalAsync(mcp, "ayrport_read_project", new { titleId, paths = new[] { "tide.txt" } }));

        // A save replaces everything, so an answer that isn't everything has no revision to save with.
        Assert.All([listed, part, rest], answer => Assert.DoesNotContain("evision", answer.GetRawText()));
    }

    [PostgresFact]
    public async Task Project_scope_is_explicit_and_preview_and_update_are_bound_to_the_saved_revision()
    {
        var context = (await Call("ayrport_context", new { })).GetProperty("artifact");
        Assert.Equal((AyrFile.MediaType, AyrFile.Format, "artifact-v1", "ayrport_save_artifact"),
            (context.GetProperty("fileType").GetString(), context.GetProperty("format").GetString(),
            context.GetProperty("projectFormat").GetString(), context.GetProperty("releaseTool").GetString()));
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
        var list = JsonNode.Parse(source.GetProperty("project").GetProperty("files")[1].GetProperty("text").GetString()!)!;
        Assert.Equal(("Tide", "1.0.0", "unknown"), ((string?)list["title"], (string?)list["version"],
            (string?)list["content"]!["audience"]));
        var ready = await Call("ayrport_prepare_preview", preview);
        Assert.Contains($"/edit?revision={revision}", ready.GetProperty("url").GetString());
        Assert.DoesNotContain("ticket", ready.GetRawText());
        var update = new { titleId, revision, releaseRevision, project = Project("<p>Evening</p>") };
        var saved = await Call("ayrport_save_project", update);
        Assert.NotEqual(revision, saved.GetProperty("revision").GetGuid());
        Assert.Contains("draft-conflict", await RefusalAsync(mcp, "ayrport_save_project", update));
        Assert.Contains("draft-conflict", await RefusalAsync(mcp, "ayrport_prepare_preview", preview));
        // That one came without the contents list, so there is nothing to look at yet.
        Assert.Contains("needs ayr.json", await RefusalAsync(mcp, "ayrport_prepare_preview",
            new { titleId, revision = saved.GetProperty("revision").GetGuid(), releaseRevision }));
        Assert.Equal(0, await CountAsync(db => db.WorkReleases));
        Assert.Equal(0, await CountAsync(db => db.ArtifactTests));
        api.Scopes = "ayrport.read ayrport.write ayrport.publish";
        await RefusalAsync(mcp, "ayrport_read_project", new { titleId });
        await RefusalAsync(mcp, "ayrport_save_project", update);
    }
}
