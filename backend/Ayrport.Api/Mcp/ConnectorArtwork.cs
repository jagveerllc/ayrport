using System.ComponentModel;
using System.Text;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ayrport.Api.Mcp;

public sealed record ArtworkInput(
    [property: Description("Describes the picture for people who can't see it, up to 250 characters")] string AltText,
    [property: Description("Up to 200 characters")] string? Caption = null,
    [property: Description("illustration for a drawing, a painting or key art, screenshot for a picture of the game itself. An illustration, unless given.")] string? Kind = null,
    [property: Description(ConnectorTools.SvgHint)] string? Svg = null);

public sealed record ArtworkChange(
    [property: Description("The picture's id from ayrport_title")] Guid Id,
    string? AltText = null,
    [property: Description("Empty text removes it")] string? Caption = null,
    [property: Description("illustration or screenshot. A logo stays a logo.")] string? Kind = null);

/// <summary>The logo and the gallery of a game or story. They are part of its listing, not of a version.</summary>
public sealed partial class ConnectorTools
{
    internal const string SvgHint = "The picture as a complete SVG with its xmlns and a viewBox: shapes, paths, gradients, animate and animateTransform. No text, CSS, filters, scripts or links. Leave it out for a PNG, JPEG or WebP file.";
    private const string LivePictures = " On a published title they are visible as soon as Ayrport has checked them, and that also needs publishing permission.";

    [McpServerTool(Name = "ayrport_save_artwork", Title = "Add cover art, screenshots or a logo", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [McpMeta("securitySchemes", JsonValue = Write), McpMeta("ui", JsonValue = Ui), McpMeta("openai/outputTemplate", GamesResource.Uri)]
    [McpMeta("openai/fileParams", JsonValue = """["logo","files"]""")]
    [Description("Add pictures to the page of a game or story: a logo, which replaces the one before, and up to 8 gallery pictures. The first gallery picture is the cover, and lists show the logo when there is one. Describe every picture. Draw one as SVG, or use PNG, JPEG or WebP files of at least 320 by 180 pixels, a logo of at least 128 by 128, and up to 16 MiB. Files from this chat go to the pictures without svg, in order." + LivePictures + Missing)]
    public Task<CallToolResult> SaveArtwork(Guid titleId, [Description("The gallery pictures to add, the cover first")] ArtworkInput[]? pictures = null,
        [Description("The gallery's picture files from this chat")] ChatFile[]? files = null,
        [Description("The logo's file from this chat: a square picture, not SVG")] ChatFile? logo = null,
        [Description("Describes the logo for people who can't see it. Needed for a new logo.")] string? logoAltText = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        pictures ??= [];
        var withLogo = !string.IsNullOrWhiteSpace(logoAltText);
        if (logo is not null && !withLogo) throw new McpException("Describe the logo in logoAltText.");
        if (pictures.Length == 0 && !withLogo) throw new McpException("Describe the pictures to add in pictures, or a logo in logoAltText.");
        var title = await FindAsync(grant, titleId, ct);
        if (PublicationKinds.IsNative(title.Kind))
            throw new McpException(title.Kind == PublicationKinds.Poem ? "A poem has no pictures."
                : $"The pictures of a {KindName(title.Kind)} are part of its versions. Save them with ayrport_save_{KindName(title.Kind)}.");
        if (title.IsPublished) RequireLiveEdit(grant);
        var room = Room((await ArtworkAsync(grant, titleId, ct)).Items);
        if (pictures.Length > room)
            throw new McpException($"The gallery has room for {room} more. Ask the person which pictures to remove, with ayrport_edit_artwork.");

        List<WorkFile> wanted = [.. pictures.Select(picture => Picture(picture.AltText, picture.Caption) with { Role = GalleryKind(picture.Kind) })];
        var contents = PictureContents([.. pictures.Select(picture => picture.Svg)], files);
        if (withLogo)
        {
            wanted.Insert(0, Picture(logoAltText, null) with { Role = "logo" });
            contents.Insert(0, logo);
        }
        if (contents.Any(content => content is not null)) Count(grant);
        return await SendFilesAsync(grant, title, new WorkPlan(null, [.. wanted], DraftOnly: !grant.CanPublish, Artwork: true), contents, ct);
    });

    [McpServerTool(Name = "ayrport_edit_artwork", Title = "Edit a title's pictures", ReadOnly = false, Destructive = true, OpenWorld = true)]
    [McpMeta("securitySchemes", JsonValue = Write)]
    [Description("Change the descriptions, captions and order of a game's or story's pictures, or remove some. Leave out what stays. On a published title the change is visible at once and also needs publishing permission. Remove a picture only when the person asked for it: it can't be brought back.")]
    public Task<CallToolResult> EditArtwork(Guid titleId, [Description(TokenHint)] string stateToken, ArtworkChange[]? pictures = null,
        [Description("Ids of gallery pictures in their new order, the cover first. Those left out follow as they are.")] Guid[]? order = null,
        [Description("Ids of the pictures or logo to remove")] Guid[]? remove = null, CancellationToken ct = default) => Execute(async grant =>
    {
        if (pictures is not { Length: > 0 } && order is not { Length: > 0 } && remove is not { Length: > 0 })
            throw new McpException("Send at least one change.");
        var title = await ForChangeAsync(grant, titleId, stateToken, ct);
        if (PublicationKinds.IsNative(title.Kind))
            throw new McpException($"The pictures of a {KindName(title.Kind)} are part of its versions. Save a new version to change them.");
        if (title.IsPublished) RequireLiveEdit(grant);

        // Everything is checked before anything changes.
        var items = (await ArtworkAsync(grant, titleId, ct)).Items.ToDictionary(item => item.Id);
        Guid[] gone = [.. (remove ?? []).Distinct()], first = [.. (order ?? []).Distinct()];
        if ((pictures ?? []).Select(change => change.Id).Concat(gone).Concat(first).Where(id => !items.ContainsKey(id)).ToArray() is [var odd, ..])
            throw new McpException($"The title has no picture {odd}. ayrport_title lists them.");
        if ((pictures ?? []).Select(change => change.Id).Concat(gone).GroupBy(id => id).FirstOrDefault(same => same.Count() > 1) is { Key: var twice })
            throw new McpException($"Send one change for picture {twice}, with all that changes.");
        if (first.Any(id => gone.Contains(id) || items[id].Kind == "logo"))
            throw new McpException("The order has gallery pictures only: no logo, and none that you remove.");
        var changes = (pictures ?? []).Select(change =>
        {
            var item = items[change.Id];
            if (item.Kind == "logo" && (change.Kind is not null || !string.IsNullOrWhiteSpace(change.Caption)))
                throw new McpException("A logo has no caption and stays a logo.");
            var text = Picture(change.AltText ?? item.AltText, change.Caption ?? item.Caption);
            return new UpdateGameMediaCommand(grant.Subject, grant.WorkspaceId, titleId, item.Id, text.AltText, text.Caption,
                item.Kind == "logo" ? null : GalleryKind(change.Kind ?? item.Kind), !grant.CanPublish);
        }).ToArray();

        foreach (var change in changes) Value(await sender.Send(change, ct));
        foreach (var id in gone)
            Value(await sender.Send(new DeleteGameMediaCommand(grant.Subject, grant.WorkspaceId, titleId, id, !grant.CanPublish), ct));
        if (first.Length > 0)
        {
            var rest = items.Values.Where(item => item.Kind != "logo" && !gone.Contains(item.Id) && !first.Contains(item.Id))
                .OrderBy(item => item.Position).Select(item => item.Id);
            Value(await sender.Send(new ReorderGameMediaCommand(grant.Subject, grant.WorkspaceId, titleId, [.. first, .. rest], !grant.CanPublish), ct));
        }
        return Result(new
        {
            title = Title(grant, await FindAsync(grant, titleId, ct)), artwork = Artwork((await ArtworkAsync(grant, titleId, ct)).Items)
        });
    });

    private static T Value<T>(MediaResult<T> result) =>
        result.Outcome == MediaOutcome.Ok && result.Value is { } value ? value
            : throw (result.Outcome is MediaOutcome.Conflict or MediaOutcome.InvalidOrder ? new McpException(Changed)
                : ApiProblems.Of(GameMediaEndpoints.Problem(result)));

    private async Task<StudioMediaListView> ArtworkAsync(AgentGrant grant, Guid titleId, CancellationToken ct) =>
        Value(await sender.Send(new ListStudioMediaQuery(grant.Subject, grant.WorkspaceId, titleId), ct));

    private static int Room(IEnumerable<StudioMediaView> items) =>
        GameMediaLimits.MaxGalleryImages - items.Count(item => item.Kind != "logo" && item.Status != Domain.Media.GameMediaStatus.Failed);

    /// <summary>The logo, then the gallery in its order. Where a logo is being replaced, both are there.</summary>
    private static object Artwork(IReadOnlyList<StudioMediaView> items) => new
    {
        pictures = items.Select(item => new { item.Id, item.Kind, item.AltText, item.Caption, item.Status, problem = item.ErrorCode }),
        roomLeft = Room(items)
    };

    private static string GalleryKind(string? kind) => kind switch
    {
        null or "" => "illustration",
        "illustration" or "screenshot" => kind,
        _ => throw new McpException("A gallery picture is an illustration or a screenshot.")
    };

    /// <summary>What there is of each picture: a drawing's bytes, or a file of the chat for the others in order. Null is still to come.</summary>
    private static List<object?> PictureContents(IReadOnlyList<string?> drawings, ChatFile[]? files)
    {
        var waiting = new Queue<ChatFile>(files ?? []);
        if (waiting.Count > drawings.Count(string.IsNullOrEmpty)) throw new McpException("Describe each file in pictures.");
        var contents = new List<object?>();
        foreach (var drawing in drawings)
        {
            if (string.IsNullOrEmpty(drawing)) contents.Add(waiting.TryDequeue(out var file) ? file : null);
            else
            {
                var svg = Encoding.UTF8.GetBytes(drawing);
                try { VectorGraphic.Read(svg); }
                catch (MediaRejectedException error) { throw new McpException($"Picture {contents.Count + 1}: {error.Message}"); }
                contents.Add(svg);
            }
        }
        return contents;
    }
}
