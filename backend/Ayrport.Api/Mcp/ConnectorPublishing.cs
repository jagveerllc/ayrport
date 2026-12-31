using System.ComponentModel;
using System.Text.Json;
using Ayrport.Api.Auth;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ayrport.Api.Mcp;

internal sealed partial class ConnectorTools
{
    private static void RequireLiveEdit(AgentGrant grant)
    {
        if (!grant.CanPublish) throw new McpException("Changing what is published also needs publishing permission.");
    }

    [McpServerTool(Name = "ayrport_edit_title", Title = "Edit a title's settings", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [McpMeta("securitySchemes", JsonValue = Write)]
    [Description("Change what Ayrport keeps about a title: its labels, its support link, whether people may download it, and the price of a draft. Send only the fields that change. On a published title the change is visible at once and also needs publishing permission. A price is only for a draft that was never public: nothing is sold before its owner publishes it in Studio. The name, the description and everything else that people read is in the title's ayr.json: save a new version to change it.")]
    public Task<CallToolResult> Edit(Guid titleId, [Description(TokenHint)] string stateToken,
        [Description("Every label it should have, by the keys from ayrport_context: {\"genre\":\"puzzle\",\"multiplayer\":false}")] Dictionary<string, JsonElement>? labels = null,
        [Description("The maker's own page for tips or a shop: a full https address. Empty text removes it.")] string? supportUrl = null,
        [Description("Whether everyone who can play it may also keep it as an .ayr file. Only when the person asked for it.")] bool? download = null,
        [Description("What a draft will cost in US dollars, such as 4.5. Only when the person named the amount, and only for an owner of the workspace.")] decimal? price = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        if (labels == null && supportUrl == null && download == null && price == null) throw new McpException("Send at least one field to change.");
        if (price != null && grant.IsApiKey) throw new McpException("An API key can’t change what a title costs. Its owner does that in Studio.");
        if (price is { } dollars && (dollars is <= 0 or > 9999 || dollars * 100 % 1 != 0))
            throw new McpException("Send the price in dollars and whole cents, such as 4.5. Its owner makes a title free in Studio.");
        var before = await ForChangeAsync(grant, titleId, stateToken, ct);
        if (before.IsPublished) RequireLiveEdit(grant);
        return Result(Title(grant, Value(await sender.Send(new UpdateWorkCommand(grant.Subject, grant.WorkspaceId, titleId, Audience: null,
            stateToken, labels is null ? null : LabelsJson.Read(labels), supportUrl, download, Paid: price == null ? null : true,
            Price: (long?)(price * 100), DraftOnly: !grant.CanPublish, Assisted: true), ct))));
    });

    [McpServerTool(Name = "ayrport_publish", Title = "Publish a title or a release", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [McpMeta("securitySchemes", JsonValue = Publish)]
    [Description("Publish a title, put another release of a published title in place, an earlier one included, or change who can open a published title. Public puts it on Ayrport for everyone, Unlisted is for anyone with the link, and Team for the members of a Team workspace. It is live at once. Only when the person asked for it, saw the preview and chose who can open it.")]
    public Task<CallToolResult> PublishTitle(Guid titleId, [Description(TokenHint)] string stateToken,
        [Description("The release to publish. Needed when none was published before and the title has several.")] Guid? releaseId = null,
        [Description("Public, Unlisted or Team. Needed for a private title.")] string? audience = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        var title = await ForChangeAsync(grant, titleId, stateToken, ct);
        var chosen = audience?.ToLowerInvariant() switch
        {
            null => title.Audience,
            "public" => WorkAudience.Public,
            "unlisted" => WorkAudience.Unlisted,
            "team" when grant.Kind == "team" => WorkAudience.Team,
            _ => throw new McpException("Choose Public, Unlisted or, in a Team workspace, Team.")
        };
        if (chosen == WorkAudience.Private)
            throw new McpException("The title is private. Ask the person who should open it, and send that audience.");
        if (title.Paid && (!title.IsPublished || chosen != title.Audience))
            throw new McpException("This title has a price. Its owner puts it on sale in Studio, where everyone can find it.");
        // Before anything changes: a refusal must leave the audience as it was.
        var release = await ToPublishAsync(grant, title, releaseId, chosen, ct);
        if (chosen != title.Audience)
            title = Value(await sender.Send(new UpdateWorkCommand(grant.Subject, grant.WorkspaceId, titleId, chosen, stateToken), ct));
        if (release != title.ActiveReleaseId)
        {
            Value(await sender.Send(new ActivateReleaseCommand(grant.Subject, grant.WorkspaceId, titleId, release,
                title.StateToken), ct));
            var (was, now) = (title, await FindAsync(grant, titleId, ct));
            // Somebody else changed it between the two steps, so what goes live isn't what the person saw.
            if (now.ActiveReleaseId != release || now.Audience != was.Audience || now.MetadataRevision != was.MetadataRevision + 1)
                throw new McpException(Changed);
            title = now;
        }
        if (!title.IsPublished)
            title = Value(await sender.Send(new SetPublicationCommand(grant.Subject, grant.WorkspaceId, titleId, true,
                title.StateToken, Assisted: true), ct));
        return Result(Title(grant, title));
    });

    /// <summary>The release that was asked for, else the active one, else the only one there is.</summary>
    private async Task<Guid> ToPublishAsync(AgentGrant grant, StudioWorkView title, Guid? asked, WorkAudience audience, CancellationToken ct)
    {
        var (id, content) = (title.ActiveReleaseId ?? default, title.Content);
        if (title.ActiveReleaseId is null || asked is not null && asked != id)
        {
            var releases = Value(await sender.Send(new ListReleasesQuery(grant.Subject, grant.WorkspaceId, title.Id), ct));
            var release = (asked, releases) switch
            {
                ({ } one, _) => releases.FirstOrDefault(release => release.Id == one)
                    ?? throw new McpException("The title has no such version that is ready. ayrport_title lists them."),
                (_, [{ } only]) => only,
                (_, []) => throw new McpException("The title has no version that is ready. Save one first, or check ayrport_upload_status."),
                _ => throw new McpException("The title has several versions. Ask the person which one, and send its releaseId from ayrport_title.")
            };
            (id, content) = (release.Id, release.Content);
        }
        return audience != WorkAudience.Public || content.Audience != ContentRating.NotSaid ? id
            : throw new McpException("This version doesn't say who its content is for. Ask the person, and save a new version whose ayr.json says it in content.");
    }

    [McpServerTool(Name = "ayrport_unpublish", Title = "Take a title offline", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [McpMeta("securitySchemes", JsonValue = Publish)]
    [Description("Take a published title offline at once. It stays in the studio and can be published again. Only when the person asked for it.")]
    public Task<CallToolResult> Unpublish(Guid titleId, [Description(TokenHint)] string stateToken, CancellationToken ct) =>
        Execute(async grant =>
        {
            var title = await ForChangeAsync(grant, titleId, stateToken, ct);
            return Result(Title(grant, Value(await sender.Send(new SetPublicationCommand(grant.Subject, grant.WorkspaceId, titleId,
                false, title.StateToken), ct))));
        });
}
