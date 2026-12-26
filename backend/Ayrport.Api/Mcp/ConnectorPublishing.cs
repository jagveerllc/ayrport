using System.ComponentModel;
using System.Text.Json;
using Ayrport.Api.Auth;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ayrport.Api.Mcp;

public sealed partial class ConnectorTools
{
    private static void RequireLiveEdit(AgentGrant grant)
    {
        if (!grant.CanPublish) throw new McpException("Changing what is published also needs publishing permission.");
    }

    [McpServerTool(Name = "ayrport_edit_title", Title = "Edit a title's listing", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [McpMeta("securitySchemes", JsonValue = Write)]
    [Description("Change the fields that you send, and only those. On a published title the change is visible at once and also needs publishing permission. The words, pictures and files are in versions: use a save tool with titleId for them.")]
    public Task<CallToolResult> Edit(Guid titleId, [Description(TokenHint)] string stateToken,
        [Description("The name")] string? title = null, string? description = null,
        [Description("Every label it should have, by the keys from ayrport_context: {\"genre\":\"puzzle\",\"multiplayer\":false}")] Dictionary<string, JsonElement>? labels = null,
        [Description("Words of your own to find a game or story by, up to 10")] string[]? tags = null,
        [Description("How to play a game")] string? controls = null, [Description("For a game: keyboard, mouse, touch, gamepad")] string[]? inputDevices = null,
        [Description("A game that works on phones")] bool? mobileFriendly = null,
        [Description("The frame of a game: wide, standard, portrait or fill")] string? displayMode = null,
        [Description("For a game or story: general, or mature with content notes")] string? suitability = null,
        [Description("What to know before opening a game or story")] string? contentNotes = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        if (title == null && description == null && labels == null && tags == null && controls == null && inputDevices == null &&
            mobileFriendly == null && displayMode == null && suitability == null && contentNotes == null)
            throw new McpException("Send at least one field to change.");
        var before = await ForChangeAsync(grant, titleId, stateToken, ct);
        if (before.IsPublished) RequireLiveEdit(grant);
        return Result(Title(grant, Value(await sender.Send(new UpdateGameCommand(grant.Subject, grant.WorkspaceId, titleId,
            title ?? before.Title, description ?? before.Description, before.Audience, stateToken,
            labels is null ? null : LabelsJson.Read(labels), controls, inputDevices, mobileFriendly, displayMode, Story: before.Story, Tags: tags,
            Rating: suitability == null && contentNotes == null ? null
                : new(suitability ?? before.Suitability, contentNotes?.Trim() ?? before.ContentNotes)), ct))));
    });

    [McpServerTool(Name = "ayrport_edit_release", Title = "Edit a release's version and notes", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [McpMeta("securitySchemes", JsonValue = Write)]
    [Description("Change the version or the notes of a release. Leave a field out to keep it. For the published release the change is visible at once and also needs publishing permission.")]
    public Task<CallToolResult> Details(Guid titleId, [Description(TokenHint)] string stateToken, Guid releaseId,
        string? version = null, [Description("What is new, up to 2,000 characters")] string? notes = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        var title = await ForChangeAsync(grant, titleId, stateToken, ct);
        if (title.IsPublished && title.ActiveReleaseId == releaseId) RequireLiveEdit(grant);
        return Result(Release(title, Value(await sender.Send(new UpdateReleaseDetailsCommand(grant.Subject, grant.WorkspaceId,
            titleId, releaseId, version, notes, GameExpectation.From(title)), ct))));
    });

    [McpServerTool(Name = "ayrport_publish", Title = "Publish a title or a release", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [McpMeta("securitySchemes", JsonValue = Publish)]
    [Description("Publish a title, or put another release of a published title in place, an earlier one included. Public puts it on Ayrport for everyone, Unlisted is for anyone with the link, and Team for the members of a Team workspace. It is live at once. Only when the person asked for it, saw the preview and chose who can open it.")]
    public Task<CallToolResult> PublishTitle(Guid titleId, [Description(TokenHint)] string stateToken,
        [Description("The release to publish. The active one, unless given.")] Guid? releaseId = null,
        [Description("Public, Unlisted or Team. Needed for a private title.")] string? audience = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        var title = await ForChangeAsync(grant, titleId, stateToken, ct);
        var chosen = audience?.ToLowerInvariant() switch
        {
            null => title.Audience,
            "public" => GameAudience.Public,
            "unlisted" => GameAudience.Unlisted,
            "team" when grant.Kind == "team" => GameAudience.Team,
            _ => throw new McpException("Choose Public, Unlisted or, in a Team workspace, Team.")
        };
        if (chosen == GameAudience.Private)
            throw new McpException("The title is private. Ask the person who should open it, and send that audience.");
        if (title.IsPublished && chosen != title.Audience)
            throw new McpException("A published title keeps its audience. Ask the person before you take it offline to change it.");
        if (chosen != title.Audience)
            title = Value(await sender.Send(new UpdateGameCommand(grant.Subject, grant.WorkspaceId, titleId, title.Title,
                title.Description, chosen, stateToken, Story: title.Story), ct));
        if (releaseId is { } release && release != title.ActiveReleaseId)
        {
            Value(await sender.Send(new ActivateReleaseCommand(grant.Subject, grant.WorkspaceId, titleId, release,
                GameExpectation.From(title)), ct));
            var (was, now) = (title, await FindAsync(grant, titleId, ct));
            // Somebody else changed it between the two steps, so what goes live isn't what the person saw.
            if (now.ActiveReleaseId != release || now.Audience != was.Audience || now.MetadataRevision != was.MetadataRevision)
                throw new McpException(Changed);
            title = now;
        }
        if (!title.IsPublished)
            title = Value(await sender.Send(new SetPublicationCommand(grant.Subject, grant.WorkspaceId, titleId, true,
                GameExpectation.From(title)), ct));
        return Result(Title(grant, title));
    });

    [McpServerTool(Name = "ayrport_unpublish", Title = "Take a title offline", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [McpMeta("securitySchemes", JsonValue = Publish)]
    [Description("Take a published title offline at once. It stays in the studio and can be published again. Only when the person asked for it.")]
    public Task<CallToolResult> Unpublish(Guid titleId, [Description(TokenHint)] string stateToken, CancellationToken ct) =>
        Execute(async grant =>
        {
            var title = await ForChangeAsync(grant, titleId, stateToken, ct);
            return Result(Title(grant, Value(await sender.Send(new SetPublicationCommand(grant.Subject, grant.WorkspaceId, titleId,
                false, GameExpectation.From(title)), ct))));
        });
}
