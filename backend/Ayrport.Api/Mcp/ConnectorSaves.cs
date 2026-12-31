using System.ComponentModel;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Format;
using Ayrport.Infrastructure.Works;
using FluentValidation;
using Jagveer.Platform.Contracts.Problems;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ayrport.Api.Mcp;

internal sealed partial class ConnectorTools
{
    private const string TitleHint = "The name of a new title. Leave it out with titleId.";
    private const string TitleIdHint = "Adds a new version to this title instead of making a new one.";
    private const string Afterwards = " Saves a private draft that only the workspace sees. It never publishes.";
    private const string Missing = " Files that this chat can't hand over get a link where the person adds them.";
    private const string ListHint =
        "ayr.json at the root is the contents list of the Ayrport format " + AyrFile.Format + ", and all that people read about the work comes from it: title, " +
        "description, language, creators, entry, content ({\"audience\":\"everyone\",\"notes\":[]}, or \"mature\" with what it has in notes; without it the title can't become " +
        "public), accessibility ({features, hazards, controls}), and as needed action, categories, tags, color, display ({layout, inputs, howTo}), " +
        "chapters, previews, boards, achievements, uses and changes. Ayrport fills in the id, the files and, for a first version, what is missing.";

    [McpServerTool(Name = "ayrport_save_artifact", Title = "Save a multimedia release", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [McpMeta("securitySchemes", JsonValue = Write), McpMeta("ui", JsonValue = Ui), McpMeta("openai/outputTemplate", WorksResource.Uri)]
    [McpMeta("openai/fileParams", JsonValue = """["file","cover"]""")]
    [Description("Save a private, inactive version of a multimedia title. Send its text files, index.html and ayr.json among them: up to 96 HTML, CSS, JS, MJS, JSON, SVG or TXT files, 1 MiB together, with relative links and nothing loaded from other sites. " + ListHint + " For a new version start from the ayr.json that ayrport_read_version gives, raise its version and say what is new in changes. A script that imports './ayrport.js' from the root gets the format's SDK there: saves, scores and achievements. Alternatively attach an .ayr file. Never include secrets." + Afterwards + Missing)]
    public Task<CallToolResult> SaveArtifact([Description(TitleHint)] string? title = null,
        [Description("What a new title is about, for an ayr.json without a description")] string? description = null,
        WorkFile[]? files = null, [Description("An .ayr file from this chat, instead of files")] ChatFile? file = null,
        [Description("With files: the cover, a PNG, JPEG or WebP picture from this chat. Without one a new version keeps the cover it had, and a new title gets a plain one.")] ChatFile? cover = null,
        [Description("Describes the cover for people who can't see it")] string? coverAltText = null,
        [Description(TitleIdHint)] Guid? titleId = null, CancellationToken ct = default) => Execute(async grant =>
    {
        if (files != null && file != null) throw new McpException("Send files or an .ayr file, never both.");
        if (files == null && cover != null) throw new McpException("An .ayr file has its cover in it. Send one only with files.");
        if (files != null)
        {
            WorkFiles.Check(files);
            Count(grant);
        }
        var picture = cover is null ? null : new CoverPicture(await chatFiles.FetchAsync(cover, ct)
            ?? throw new McpException("The cover couldn't be read from this chat."), coverAltText);
        var saved = await TitleAsync(grant, titleId, title, description, ct);
        return await OnDraftAsync(saved, async () =>
        {
            if (files == null)
                return await SendFilesAsync(grant, saved, new VersionPlan([new(VersionFileKinds.Build)]), [file], ct);
            var parts = WorkFiles.Complete(files, new(saved.FileId ?? saved.Id, saved.FileId is null, saved.Title,
                    saved.Description, await MakerAsync(grant, ct)),
                picture ?? (saved.FileId is null ? null : await KeptCoverAsync(grant, saved.Id, ct)));
            using var packed = new MemoryStream();
            try { await AyrPack.WriteAsync(parts, packed, ct: ct); }
            catch (AyrException error) { throw ProjectParts.Refusal(error); }
            packed.Position = 0;
            var upload = Value(await sender.Send(new UploadPackageCommand(grant.Subject, grant.WorkspaceId, saved.Id, packed.Length,
                AyrFile.MediaType, packed), ct));
            return Result(await SavedAsync(grant, saved, upload.Id, ct));
        });
    });

    private async Task<string> MakerAsync(AgentGrant grant, CancellationToken ct) =>
        await makers.BylineAsync(grant.WorkspaceId, grant.Subject, ct) ?? grant.Name;

    /// <summary>The cover of the newest version, for one that comes without: a chat can't send again what it never had.</summary>
    private async Task<CoverPicture?> KeptCoverAsync(AgentGrant grant, Guid titleId, CancellationToken ct)
    {
        if ((await sender.Send(new ReadVersionQuery(grant.Subject, grant.WorkspaceId, titleId), ct)).Value is not { } version ||
            !version.List.TryGetProperty("cover", out var cover) || cover.GetProperty("file").GetString() is not { } path ||
            version.Files.All(file => file.Path != path) || !releases.CanRead(version.Id, [path])) return null;
        using var content = new MemoryStream();
        await releases.CopyAsync(version.Id, path, content, ct);
        return new(content.ToArray(), cover.GetProperty("alt").GetString(), Kept: true);
    }

    private static VersionFile Picture(string? altText, string? caption) =>
        !MediaText.IsAltText(altText) ? throw new McpException(MediaText.AltTextRule)
        : !MediaText.IsCaption(caption) ? throw new McpException(MediaText.CaptionRule)
        : new VersionFile(VersionFileKinds.Picture, altText!.Trim(), MediaText.Caption(caption));

    /// <summary>One budget with the studio's uploads: only what brings bytes counts.</summary>
    private void Count(AgentGrant grant)
    {
        if (!limits.TryUpload("sub:" + grant.Subject)) throw new McpException("Upload limit reached. Wait a minute before trying again.");
    }

    /// <summary>
    /// Keeps the plan and takes the files that are here: bytes, or a file of the chat. The person sends the others with
    /// the link, and also those that couldn't be used.
    /// </summary>
    private async Task<CallToolResult> SendFilesAsync(AgentGrant grant, StudioWorkView title, VersionPlan plan,
        IReadOnlyList<object?> contents, CancellationToken ct)
    {
        var started = Value(await sender.Send(new StartVersionCommand(grant.Subject, grant.WorkspaceId, title.Id, plan), ct));
        var problems = new List<string>();
        for (var i = 0; i < contents.Count && i < plan.Files.Length; i++)
        {
            if (contents[i] is null) continue;
            if ((contents[i] is ChatFile file ? await chatFiles.FetchAsync(file, ct) : (byte[])contents[i]!) is not { } bytes)
            {
                problems.Add($"File {i + 1} couldn't be read from this chat.");
                continue;
            }
            using var stream = new MemoryStream(bytes);
            try { await versionFiles.TakeAsync(started.Version, i, stream, bytes.Length, ct); }
            catch (Exception error) when (Reason(error) is { } reason) { problems.Add($"File {i + 1}: {reason}"); }
        }
        return Result(await SavedAsync(grant, title, started.Version.Id, ct, started, string.Join(" ", problems)));
    }

    /// <summary>What went wrong after the title was made, so that trying again doesn't make another.</summary>
    private static async Task<CallToolResult> OnDraftAsync(StudioWorkView title, Func<Task<CallToolResult>> add)
    {
        try { return await add(); }
        catch (Exception error) when (Reason(error) is { } reason)
        {
            throw new McpException($"{reason} The title is there: use titleId {title.Id} when you try again.");
        }
    }

    private async Task<StudioWorkView> TitleAsync(AgentGrant grant, Guid? titleId, string? title, string? description, CancellationToken ct)
    {
        if (titleId is { } id) return await FindAsync(grant, id, ct);
        if (string.IsNullOrWhiteSpace(title)) throw new McpException("Give the new title a name, or titleId to add a version to one.");
        var made = await sender.Send(new CreateWorkCommand(grant.Subject, grant.WorkspaceId, null, title,
            description ?? ""), ct);
        if (made.Work is { } work) return await FindAsync(grant, work.Id, ct);
        throw new McpException(made.Decision switch
        {
            DraftCreationDecision.QuotaExceeded => "The workspace has as many titles as its plan allows.",
            DraftCreationDecision.PublisherOffline => StudioProblems.Detail(StudioOutcome.PublisherOffline),
            DraftCreationDecision.CreateConflict => "Another change came at the same moment. Look in ayrport_titles before you try again.",
            _ => "This workspace can't take new titles from you."
        });
    }

    private async Task<object> SavedAsync(AgentGrant grant, StudioWorkView title, Guid uploadId, CancellationToken ct,
        StartedVersion? started = null, string problems = "")
    {
        var version = await sender.Send(new GetVersionStatusQuery(grant.Subject, grant.WorkspaceId, title.Id, uploadId), ct)
            ?? throw new McpException("This version isn't there. Read ayrport_title for the releases that are.");
        var missing = version.Version is not { State: PendingVersionState.Waiting } waiting ? []
            : waiting.Plan.Files.Index().Where(file => file.Item.Id is null).ToArray();
        var artwork = version.Version?.Plan.Artwork == true;
        var bare = version.Status == "Ready" && !artwork &&
            (await ArtworkAsync(grant, title.Id, ct)).Items.All(item => item.Kind is "logo" or "cover");
        return new
        {
            titleId = title.Id, kind = "artifact", title = title.Title, title.IsPublished, url = StudioUrl(grant, title.Id),
            uploadId, version.Status, version.ReleaseId,
            previewUrl = version.ReleaseId is { } release ? PreviewUrl(title.Id, release) : null,
            problem = version.Problem ?? (problems.Length > 0 ? problems : null),
            missingFiles = missing.Length == 0 ? null : missing.Select(file => new { file.Index, file.Item.Kind, file.Item.Role, description = file.Item.AltText }),
            upload = founding.Enabled || missing.Length == 0 || started is null ? null : new
            {
                page = VersionLinks.Page(app.PublicUrl, started.Link), endsAt = started.Version.LinkEndsAt,
                address = app.PublicUrl + UploadLinkEndpoints.Path, key = started.Link,
                command = $"curl -X POST -T FILE -H '{UploadLinkEndpoints.Header}: {started.Link}' {app.PublicUrl}{UploadLinkEndpoints.Path}/files/{missing[0].Index}"
            },
            artwork,
            next = version.Status switch
            {
                "Waiting" when founding.Enabled =>
                    "Upload links are disabled for this catalog. Save again with titleId and supply the files directly.",
                "Waiting" when started is null && artwork =>
                    "Pictures are missing. The person adds them with the link they got, which works for an hour. For a new link, save those again that aren't in ayrport_title.",
                "Waiting" when started is null =>
                    "Files are missing. The person adds them with the link they got, which works for an hour. Save again with titleId for a new link.",
                "Waiting" => "Give the person upload.page as a link. They add the missing files there, without signing in, or in the box that this chat shows. " +
                    "If you have the files and a shell that reaches the internet, run upload.command for each. Then check ayrport_upload_status.",
                "Ready" when artwork => (title.IsPublished ? "The pictures are on the title's page now." : "The pictures are in the private draft.") +
                    " ayrport_title lists them, and ayrport_edit_artwork changes their words and order.",
                "Failed" when artwork => "ayrport_title says which picture failed and why. Save only that one again.",
                "Ready" => (title.IsPublished
                    ? "Show the person the private preview. The published version stays until they ask you to publish this one."
                    : "Show the person the private preview. Publish it only when they ask, for the audience they choose.") +
                    (bare ? " Its page has no pictures besides the cover: offer to add some with ayrport_save_artwork." : ""),
                "Failed" => "Tell the person what went wrong. Save again with titleId when it is fixed.",
                _ => "Ayrport is checking it. Check ayrport_upload_status every few seconds until it is Ready."
            }
        };
    }
}
