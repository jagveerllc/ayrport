using System.ComponentModel;
using System.Text.Json;
using Ayrport.Api.Auth;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ayrport.Api.Mcp;

/// <summary>Who made a story, poem, graphic or track, and how. A field that is left out stays.</summary>
public sealed record WorkChange(
    [property: Description("The byline")] string? Author = null,
    [property: Description("A language tag such as en or pt-BR")] string? Language = null,
    [property: Description("Who else to thank, and sources. Empty text removes it.")] string? Credits = null,
    [property: Description("How it was made, with the AI tools that were used. Empty text removes it.")] string? Process = null,
    [property: Description("Empty text removes it")] string? License = null,
    [property: Description("What helps people read or hear it, such as captions, up to 12")] string[]? Accessibility = null,
    [property: Description("For a story: how many minutes it takes to read")] int? Minutes = null,
    [property: Description("For a story: it is read aloud")] bool? Narrated = null)
{
    public WorkMetadata Of(WorkMetadata before) => before with
    {
        Author = Author ?? before.Author, Language = Language ?? before.Language, Credits = Credits ?? before.Credits,
        Process = Process ?? before.Process, License = License ?? before.License,
        Accessibility = Accessibility ?? before.Accessibility, Minutes = Minutes ?? before.Minutes,
        Narrated = Narrated ?? before.Narrated
    };
}

public sealed partial class ConnectorTools
{
    private static void RequireLiveEdit(AgentGrant grant)
    {
        if (!grant.CanPublish) throw new McpException("Changing what is published also needs publishing permission.");
    }

    [McpServerTool(Name = "ayrport_edit_title", Title = "Edit a title's listing", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [McpMeta("securitySchemes", JsonValue = Write)]
    [Description("Change the fields that you send, and only those. On a published title the change is visible at once and also needs publishing permission. A price is only for a draft that was never public: nothing is sold before its owner publishes it in Studio. The words and files of a title are in its versions, and the pictures of a game or story are its artwork: neither changes here.")]
    public Task<CallToolResult> Edit(Guid titleId, [Description(TokenHint)] string stateToken,
        [Description("The name")] string? title = null, string? description = null,
        [Description("Every label it should have, by the keys from ayrport_context: {\"genre\":\"puzzle\",\"multiplayer\":false}")] Dictionary<string, JsonElement>? labels = null,
        [Description("Words of your own to find it by, up to 10")] string[]? tags = null,
        [Description("How to play a game")] string? controls = null, [Description("For a game: keyboard, mouse, touch, gamepad")] string[]? inputDevices = null,
        [Description("A game that works on phones")] bool? mobileFriendly = null,
        [Description("The frame of a game: wide, standard, portrait or fill")] string? displayMode = null,
        [Description("For a game or story: general, or mature with content notes")] string? suitability = null,
        [Description("What to know before opening it")] string? contentNotes = null,
        [Description("The maker's own page for tips or a shop: a full https address. Empty text removes it.")] string? supportUrl = null,
        [Description("The page's color, such as #ffb224. Empty text removes it.")] string? color = null,
        [Description("For a story, poem, graphic or track: the byline and the other fields that change")] WorkChange? details = null,
        [Description("What a draft will cost in US dollars, such as 4.5. Only when the person named the amount, and only for an owner of the workspace.")] decimal? price = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        if (title == null && description == null && labels == null && tags == null && controls == null && inputDevices == null &&
            mobileFriendly == null && displayMode == null && suitability == null && contentNotes == null &&
            supportUrl == null && color == null && details == null && price == null)
            throw new McpException("Send at least one field to change.");
        if (price != null && grant.IsApiKey) throw new McpException("An API key can’t change what a title costs. Its owner does that in Studio.");
        if (price is { } dollars && (dollars is <= 0 or > 9999 || dollars * 100 % 1 != 0))
            throw new McpException("Send the price in dollars and whole cents, such as 4.5. Its owner makes a title free in Studio.");
        var before = await ForChangeAsync(grant, titleId, stateToken, ct);
        if (details != null && before.Work == null) throw new McpException("A game has no byline or language.");
        if (before.IsPublished) RequireLiveEdit(grant);
        return Result(Title(grant, Value(await sender.Send(new UpdateGameCommand(grant.Subject, grant.WorkspaceId, titleId,
            title ?? before.Title, description ?? before.Description, before.Audience, stateToken,
            labels is null ? null : LabelsJson.Read(labels), controls, inputDevices, mobileFriendly, displayMode,
            Work: details == null ? before.Work : details.Of(before.Work!), Tags: tags,
            Rating: suitability == null && contentNotes == null ? null
                : new(suitability ?? before.Suitability, contentNotes?.Trim() ?? before.ContentNotes),
            SupportUrl: supportUrl, Color: color, Paid: price == null ? null : true, Price: (long?)(price * 100), Assisted: true), ct))));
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
    [Description("Publish a title, put another release of a published title in place, an earlier one included, or change who can open a published title. Public puts it on Ayrport for everyone, Unlisted is for anyone with the link, and Team for the members of a Team workspace. It is live at once. Only when the person asked for it, saw the preview and chose who can open it.")]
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
        if (title.Paid && (!title.IsPublished || chosen != title.Audience))
            throw new McpException("This title has a price. Its owner puts it on sale in Studio, where everyone can find it.");
        if (chosen != title.Audience)
            title = Value(await sender.Send(new UpdateGameCommand(grant.Subject, grant.WorkspaceId, titleId, title.Title,
                title.Description, chosen, stateToken, Work: title.Work), ct));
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
                GameExpectation.From(title), Assisted: true), ct));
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
