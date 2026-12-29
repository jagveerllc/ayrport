using System.ComponentModel;
using System.Globalization;
using System.Text;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Media;
using FluentValidation;
using Jagveer.Platform.Contracts.Problems;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ayrport.Api.Mcp;

/// <summary>What a poem, graphic or track says about itself on its page.</summary>
public sealed record WorkDetails(
    [property: Description("The byline. The workspace's public name, unless given.")] string? Author = null,
    [property: Description("A language tag such as en or pt-BR")] string Language = "en",
    [property: Description("Up to 12 words to find it by")] string[]? Tags = null,
    [property: Description("Who else to thank, and sources")] string? Credits = null,
    [property: Description("How it was made, with the AI tools that were used")] string? Process = null,
    string? License = null,
    [property: Description("What people should know before they open it")] string? ContentNotes = null);

public sealed record PictureInput(
    [property: Description("Describes the picture for people who can't see it, up to 250 characters")] string AltText,
    [property: Description("Up to 200 characters")] string? Caption = null,
    [property: Description(ConnectorTools.SvgHint)] string? Svg = null,
    [property: Description("Keeps a picture that the title has, by its id from ayrport_read_version, instead of a new one. Its caption stays unless you send one.")] Guid? Id = null);

public sealed partial class ConnectorTools
{
    private const string TitleHint = "The name of a new title. Leave it out with titleId.";
    private const string TitleIdHint = "Adds a new version to this title instead of making a new one. Its listing stays as it is.";
    private const string DescriptionHint = "What the listing of a new title says, up to 2,000 characters";
    private const string VersionHint = "A short label for this version, such as 1.2";
    private const string DetailsHint = "The byline, language and notes on the page. Leave them out of a new version to keep them; what you send replaces them all.";
    private const string Afterwards = " Saves a private draft that only the workspace sees. It never publishes.";
    private const string Missing = " Files that this chat can't hand over get a link where the person adds them.";

    [McpServerTool(Name = "ayrport_save_game", Title = "Save a browser game", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [McpMeta("securitySchemes", JsonValue = Write), McpMeta("ui", JsonValue = Ui), McpMeta("openai/outputTemplate", GamesResource.Uri)]
    [McpMeta("openai/fileParams", JsonValue = """["zip"]""")]
    [Description("Save a game that runs in a browser, as a new title or a new version. Send small games as text files with index.html at the root: up to 96 HTML, CSS, JS, MJS, JSON, SVG or TXT files, 1 MiB together, with relative links and nothing loaded from other sites. Larger games and other files go into a ZIP. Never include secrets." + Afterwards + Missing)]
    public Task<CallToolResult> SaveGame([Description(TitleHint)] string? title = null, [Description(DescriptionHint)] string? description = null,
        GameFile[]? files = null, [Description("A ZIP of the build from this chat")] ChatFile? zip = null,
        [Description(TitleIdHint)] Guid? titleId = null, [Description(VersionHint)] string? version = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        using var packed = files is { Length: > 0 } ? GameFiles.Pack(files) : null;
        return await SaveBuildAsync(grant, PublicationKinds.Game, titleId, title, description, null, packed, zip, version, ct);
    });

    [McpServerTool(Name = "ayrport_save_story", Title = "Save a story", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [McpMeta("securitySchemes", JsonValue = Write), McpMeta("ui", JsonValue = Ui), McpMeta("openai/outputTemplate", GamesResource.Uri)]
    [McpMeta("openai/fileParams", JsonValue = """["zip"]""")]
    [Description("Save a story, as a new title or a new version. Write it as scenes, and Ayrport makes the reader around them. The first scene is the start, and each leads to the one after it. When readers choose the way, give the scenes ids: then a scene without choices or next is an ending, and no way leads back. A story that was built another way goes into a ZIP." + Afterwards + Missing)]
    public Task<CallToolResult> SaveStory([Description("The name of a new story, up to 100 characters. Leave it out with titleId.")] string? title = null,
        [Description(DescriptionHint)] string? description = null, StoryScene[]? scenes = null,
        [Description("The byline of a new story. The workspace's public name, unless given.")] string? author = null,
        [Description("A language tag such as en or pt-BR")] string language = "en",
        [Description("Who else to thank, for a new story")] string? credits = null,
        [Description("A ZIP of the build from this chat, instead of scenes")] ChatFile? zip = null,
        [Description(TitleIdHint)] Guid? titleId = null, [Description(VersionHint)] string? version = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        // The reader shows the story's name, which a new version keeps.
        var name = titleId is { } id ? (await FindAsync(grant, id, ct)).Title : title;
        if (!StoryMetadata.KnownLanguage(language)) throw new McpException("Enter a language tag such as en or pt-BR.");
        var (packed, minutes) = scenes is { Length: > 0 } ? StoryBuild.Write(name ?? "", language, scenes) : (null, 5);
        using var build = packed;
        var story = new StoryMetadata
        {
            Author = author ?? await AuthorAsync(grant, ct), Language = language, Minutes = minutes, Credits = credits ?? ""
        };
        return await SaveBuildAsync(grant, PublicationKinds.Story, titleId, title, description, story, build, zip, version, ct);
    });

    [McpServerTool(Name = "ayrport_save_poem", Title = "Save a poem", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [McpMeta("securitySchemes", JsonValue = Write)]
    [Description("Save a poem, as a new title or a new version. Its lines and spaces stay as they are written." + Afterwards)]
    public Task<CallToolResult> SavePoem([Description("Plain text, up to 64 KiB")] string text, [Description(TitleHint)] string? title = null,
        [Description(DescriptionHint)] string? description = null,
        [Description("A passage of the text that people may see before they open it, up to 1,000 characters")] string? excerpt = null,
        [Description(DetailsHint)] WorkDetails? details = null,
        [Description(TitleIdHint)] Guid? titleId = null, [Description(VersionHint)] string? version = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        var edition = EditionOf(details, titleId is { } id ? await NewestEditionAsync(grant, id, ct) : null, await AuthorAsync(grant, ct)) with
        {
            Text = text, Excerpt = excerpt
        };
        Check(edition.Validate(PublicationKinds.Poem), version);
        var poem = await TitleAsync(grant, PublicationKinds.Poem, titleId, title, description, null, ct);
        return await OnDraftAsync(poem, async () =>
        {
            var release = Guid.CreateVersion7();
            var made = await sender.Send(new CreateEditionCommand(grant.Subject, grant.WorkspaceId, poem.Id, edition,
                !grant.CanPublish, new DraftedEdition(release, version)), ct);
            if (made.Outcome != EditionOutcome.Ok) throw ApiProblems.Of(NativeEndpoints.Problem(made));
            return Result(await SavedAsync(grant, poem, release, ct));
        });
    });

    [McpServerTool(Name = "ayrport_save_graphic", Title = "Save a graphic", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [McpMeta("securitySchemes", JsonValue = Write), McpMeta("ui", JsonValue = Ui), McpMeta("openai/outputTemplate", GamesResource.Uri)]
    [McpMeta("openai/fileParams", JsonValue = """["files"]""")]
    [Description("Save an illustration, photo or series of 1 to 8 pictures, as a new title or a new version. Describe every picture. Draw one as SVG, or use PNG, JPEG or WebP files of at least 320 by 180 pixels and up to 16 MiB. Files from this chat go to the pictures without svg or id, in order. A new version has the pictures that you send and no others: keep one by its id." + Afterwards + Missing)]
    public Task<CallToolResult> SaveGraphic(PictureInput[] pictures, [Description("The picture files from this chat")] ChatFile[]? files = null,
        [Description(TitleHint)] string? title = null, [Description(DescriptionHint)] string? description = null,
        [Description("People may download the pictures")] bool allowDownload = false,
        [Description(DetailsHint)] WorkDetails? details = null,
        [Description(TitleIdHint)] Guid? titleId = null, [Description(VersionHint)] string? version = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        if (pictures.Length is 0 or > GameMediaLimits.MaxGalleryImages)
            throw new McpException($"Describe 1 to {GameMediaLimits.MaxGalleryImages} pictures.");
        if (pictures.Any(picture => picture.Id is not null && !string.IsNullOrEmpty(picture.Svg)))
            throw new McpException("Send a picture's id to keep it, or svg for a new one, not both.");
        var contents = PictureContents([.. pictures.Where(picture => picture.Id is null).Select(picture => picture.Svg)], files);
        var kept = pictures.Any(picture => picture.Id is not null)
            ? titleId is { } id ? (await ArtworkAsync(grant, id, ct)).Items.ToDictionary(item => item.Id)
                : throw new McpException("A new title has no pictures to keep. Send titleId with their ids.") : [];
        var (wanted, changes) = (new List<WorkFile>(), new List<UpdateGameMediaCommand>());
        foreach (var picture in pictures)
        {
            if (picture.Id is not { } old)
            {
                wanted.Add(Picture(picture.AltText, picture.Caption));
                continue;
            }
            if (kept.GetValueOrDefault(old) is not { Status: GameMediaStatus.Ready } item)
                throw new McpException($"The title has no picture {old}. ayrport_read_version lists them.");
            contents.Insert(wanted.Count, null);
            wanted.Add(Picture(picture.AltText, picture.Caption ?? item.Caption) with { Id = old });
            if (wanted[^1].AltText != item.AltText || wanted[^1].Caption != item.Caption)
                changes.Add(new(grant.Subject, grant.WorkspaceId, titleId!.Value, old, wanted[^1].AltText, wanted[^1].Caption, null, !grant.CanPublish));
        }
        var edition = EditionOf(details, titleId is { } before ? await NewestEditionAsync(grant, before, ct) : null, await AuthorAsync(grant, ct)) with
        {
            AllowDownload = allowDownload
        };
        var plan = new WorkPlan(edition, [.. wanted], version, !grant.CanPublish);
        Check(plan.WithFiles()!.Validate(PublicationKinds.Image), version);
        // An edition takes the words that its pictures have when it is made.
        foreach (var change in changes) Value(await sender.Send(change, ct));
        return await SaveFilesAsync(grant, PublicationKinds.Image, titleId, title, description, null, plan, contents, ct);
    });

    [McpServerTool(Name = "ayrport_save_track", Title = "Save a music track", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [McpMeta("securitySchemes", JsonValue = Write), McpMeta("ui", JsonValue = Ui), McpMeta("openai/outputTemplate", GamesResource.Uri)]
    [McpMeta("openai/fileParams", JsonValue = """["recording","cover"]""")]
    [Description("Save a song or another recording of up to 15 minutes, as a new title or a new version. The recording is an MP3 or WAV file of up to 96 MB, and its cover a PNG, JPEG or WebP picture. With keepRecording a new version changes only the cover, the lyrics or the details." + Afterwards + Missing)]
    public Task<CallToolResult> SaveTrack([Description("The MP3 or WAV file from this chat")] ChatFile? recording = null,
        [Description("The cover picture from this chat")] ChatFile? cover = null,
        [Description("Describes the cover for people who can't see it. Leave it out for a track without a cover.")] string? coverAltText = null,
        [Description("The lyrics, or a transcript. With keepRecording they stay, unless you send others.")] string? lyrics = null,
        [Description("Where the sample starts that people hear while they browse, in seconds")] int? sampleStartSeconds = null,
        [Description("How long the sample is: 5 to 30 seconds")] int? sampleSeconds = null,
        [Description(TitleHint)] string? title = null, [Description(DescriptionHint)] string? description = null,
        [Description(DetailsHint)] WorkDetails? details = null,
        [Description(TitleIdHint)] Guid? titleId = null, [Description(VersionHint)] string? version = null,
        [Description("Keeps the recording and the sample of the title's newest version, and its cover unless you describe a new one in coverAltText")] bool keepRecording = false,
        CancellationToken ct = default) => Execute(async grant =>
    {
        if (cover is not null && string.IsNullOrWhiteSpace(coverAltText)) throw new McpException("Describe the cover in coverAltText.");
        if (sampleStartSeconds.HasValue != sampleSeconds.HasValue ||
            sampleStartSeconds is { } start && !AudioArtifact.ValidClip(start, sampleSeconds!.Value))
            throw ApiProblems.Of(AudioEndpoints.Problem(TrackOutcome.InvalidClip));
        var before = titleId is { } id ? await NewestEditionAsync(grant, id, ct) : null;
        if (keepRecording)
        {
            if (before?.AudioId is null) throw new McpException("There is no recording to keep. Send titleId of a track that has one.");
            if (recording is not null || sampleStartSeconds is not null)
                throw new McpException("Another recording or sample needs the file again: send it, without keepRecording.");
        }
        var edition = EditionOf(details, before, await AuthorAsync(grant, ct)) with { Lyrics = keepRecording ? lyrics ?? before!.Lyrics : lyrics };
        List<WorkFile> files = [keepRecording
            ? new(WorkFileKinds.Recording, Id: before!.AudioId, ClipId: before.ClipAudioId)
            : new(WorkFileKinds.Recording, ClipStartSeconds: sampleStartSeconds, ClipDurationSeconds: sampleSeconds)];
        if (!string.IsNullOrWhiteSpace(coverAltText)) files.Add(Picture(coverAltText, null));
        else if (keepRecording && before!.Images is [var picture, ..])
            files.Add(new(WorkFileKinds.Picture, picture.AltText, picture.Caption, picture.Id));
        return await SaveFilesAsync(grant, PublicationKinds.Track, titleId, title, description, null,
            new WorkPlan(edition, [.. files], version, !grant.CanPublish), [recording, cover], ct);
    });

    private static WorkFile Picture(string? altText, string? caption) =>
        !MediaText.IsAltText(altText) ? throw new McpException(MediaText.AltTextRule)
        : !MediaText.IsCaption(caption) ? throw new McpException(MediaText.CaptionRule)
        : new WorkFile(WorkFileKinds.Picture, altText!.Trim(), MediaText.Caption(caption));

    private async Task<string> AuthorAsync(AgentGrant grant, CancellationToken ct) =>
        Name((await makers.FindAsync([grant.WorkspaceId], grant.Subject, ct)).GetValueOrDefault(grant.WorkspaceId)?.Profile) ?? grant.Name;

    /// <summary>What a poem, graphic or track says in its newest version; null without one.</summary>
    private async Task<NativeEdition?> NewestEditionAsync(AgentGrant grant, Guid titleId, CancellationToken ct) =>
        Value(await sender.Send(new ListReleasesQuery(grant.Subject, grant.WorkspaceId, titleId, 0, 1), ct)) is [{ } newest]
            ? (await sender.Send(new ExportEditionQuery(grant.Subject, grant.WorkspaceId, titleId, newest.Id), ct))?.Edition : null;

    /// <summary>
    /// The details as they were sent, or those of the version before. What only the studio's form asks for stays in any case.
    /// </summary>
    private static EditionInput EditionOf(WorkDetails? details, NativeEdition? before, string author)
    {
        details ??= before is null ? new WorkDetails() : Details(before);
        return new EditionInput
        {
            Author = string.IsNullOrWhiteSpace(details.Author) ? author : details.Author, Language = details.Language,
            Tags = details.Tags ?? [], Credits = details.Credits, Process = details.Process, License = details.License,
            ContentNotes = details.ContentNotes, Accessibility = before?.Accessibility ?? [], Direction = before?.Direction ?? "auto"
        };
    }

    private static WorkDetails Details(NativeEdition edition) => new(edition.Author, edition.Language, edition.Tags, edition.Credits,
        edition.Process, edition.License, edition.ContentNotes);

    private static void Check(string? problem, string? version)
    {
        if (problem is not null) throw new McpException(problem);
        if (!ReleaseDetails.IsValidVersion(version)) throw new McpException(UpdateReleaseDetailsCommandValidator.InvalidVersion);
    }

    /// <summary>One budget with the studio's uploads: only what brings bytes counts.</summary>
    private void Count(AgentGrant grant)
    {
        if (!limits.TryUpload("sub:" + grant.Subject)) throw new McpException("Upload limit reached. Wait a minute before trying again.");
    }

    private async Task<CallToolResult> SaveBuildAsync(AgentGrant grant, string kind, Guid? titleId, string? title, string? description,
        StoryMetadata? story, Stream? build, ChatFile? zip, string? version, CancellationToken ct)
    {
        if (build is null)
            return await SaveFilesAsync(grant, kind, titleId, title, description, story,
                new WorkPlan(null, [new(WorkFileKinds.Build)], version), [zip], ct);
        Check(null, version);
        Count(grant);
        var saved = await TitleAsync(grant, kind, titleId, title, description, story, ct);
        return await OnDraftAsync(saved, async () =>
        {
            var upload = Value(await sender.Send(new UploadPackageCommand(grant.Subject, grant.WorkspaceId, saved.Id, build.Length,
                "application/zip", build, version), ct));
            return Result(await SavedAsync(grant, saved, upload.Id, ct));
        });
    }

    private async Task<CallToolResult> SaveFilesAsync(AgentGrant grant, string kind, Guid? titleId, string? title, string? description,
        StoryMetadata? story, WorkPlan plan, IReadOnlyList<object?> contents, CancellationToken ct)
    {
        Check(plan.WithFiles()?.Validate(kind), plan.Version);
        // A build counts when it arrives.
        if (plan.Edition is not null && contents.Any(content => content is not null)) Count(grant);
        var saved = await TitleAsync(grant, kind, titleId, title, description, story, ct);
        return await OnDraftAsync(saved, () => SendFilesAsync(grant, saved, plan, contents, ct));
    }

    /// <summary>
    /// Keeps the plan and takes the files that are here: bytes, or a file of the chat. The person sends the others with
    /// the link, and also those that couldn't be used.
    /// </summary>
    private async Task<CallToolResult> SendFilesAsync(AgentGrant grant, StudioGameView title, WorkPlan plan,
        IReadOnlyList<object?> contents, CancellationToken ct)
    {
        var started = Value(await sender.Send(new StartWorkCommand(grant.Subject, grant.WorkspaceId, title.Id, plan), ct));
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
            try { await workFiles.TakeAsync(started.Work, i, stream, bytes.Length, ct); }
            catch (Exception error) when (Reason(error) is { } reason) { problems.Add($"File {i + 1}: {reason}"); }
        }
        return Result(await SavedAsync(grant, title, started.Work.Id, ct, started, string.Join(" ", problems)));
    }

    /// <summary>What went wrong after the title was made, so that trying again doesn't make another.</summary>
    private static async Task<CallToolResult> OnDraftAsync(StudioGameView title, Func<Task<CallToolResult>> add)
    {
        try { return await add(); }
        catch (Exception error) when (Reason(error) is { } reason)
        {
            throw new McpException($"{reason} The title is there: use titleId {title.Id} when you try again.");
        }
    }

    private async Task<StudioGameView> TitleAsync(AgentGrant grant, string kind, Guid? titleId, string? title, string? description,
        StoryMetadata? story, CancellationToken ct)
    {
        if (titleId is { } id)
        {
            var existing = await FindAsync(grant, id, ct);
            return existing.Kind == kind ? existing
                : throw new McpException($"This title is a {KindName(existing.Kind)}. Save it with ayrport_save_{KindName(existing.Kind)}.");
        }
        if (string.IsNullOrWhiteSpace(title)) throw new McpException("Give the new title a name, or titleId to add a version to one.");
        var slug = Slug(title, kind);
        foreach (var name in new[] { slug, slug + "-2", slug + "-3", $"{slug}-{Guid.NewGuid().ToString("N")[..8]}" })
        {
            var made = await sender.Send(new CreateGameCommand(grant.Subject, grant.WorkspaceId, name, title, description ?? "", kind, story), ct);
            if (made.Game is { } game) return await FindAsync(grant, game.Id, ct);
            if (made.Decision != DraftCreationDecision.SlugConflict)
                throw new McpException(made.Decision switch
                {
                    DraftCreationDecision.QuotaExceeded => "The workspace has as many titles as its plan allows.",
                    DraftCreationDecision.PublisherOffline => StudioProblems.Detail(StudioOutcome.PublisherOffline),
                    DraftCreationDecision.CreateConflict => "Another change came at the same moment. Look in ayrport_titles before you try again.",
                    _ => "This workspace can't take new titles from you."
                });
        }
        throw new McpException("Choose another name for the title.");
    }

    /// <summary>"Où est la mer ?" is ou-est-la-mer. A name without Latin letters or digits has the kind's.</summary>
    internal static string Slug(string title, string kind)
    {
        var slug = new StringBuilder();
        foreach (var c in title.Normalize(NormalizationForm.FormD).ToLowerInvariant())
            if (char.IsAsciiLetterOrDigit(c)) slug.Append(c);
            else if (c != '\'' && c != '’' && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark &&
                slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        var text = slug.ToString()[..Math.Min(slug.Length, 80)].Trim('-');
        return text.Length > 0 ? text : KindName(kind);
    }

    private async Task<object> SavedAsync(AgentGrant grant, StudioGameView title, Guid uploadId, CancellationToken ct,
        StartedWork? started = null, string problems = "")
    {
        var version = await sender.Send(new GetWorkStatusQuery(grant.Subject, grant.WorkspaceId, title.Id, uploadId), ct)
            ?? throw new McpException("This version isn't there. Read ayrport_title for the releases that are.");
        var missing = version.Work is not { State: PendingWorkState.Waiting } work ? []
            : work.Plan.Files.Index().Where(file => file.Item.Id is null).ToArray();
        var artwork = version.Work?.Plan.Artwork == true;
        var bare = version.Status == "Ready" && !artwork && !PublicationKinds.IsNative(title.Kind) &&
            (await ArtworkAsync(grant, title.Id, ct)).Items.All(item => item.Kind == "logo");
        return new
        {
            titleId = title.Id, kind = KindName(title.Kind), title = title.Title, title.IsPublished, url = StudioUrl(grant, title.Id, title.Kind),
            uploadId, version.Status, version.ReleaseId,
            previewUrl = version.ReleaseId is { } release ? PreviewUrl(title.Id, title.Kind, release) : null,
            problem = version.Problem ?? (problems.Length > 0 ? problems : null),
            missingFiles = missing.Length == 0 ? null : missing.Select(file => new { file.Index, file.Item.Kind, file.Item.Role, description = file.Item.AltText }),
            upload = founding.Enabled || missing.Length == 0 || started is null ? null : new
            {
                page = WorkLinks.Page(app.PublicUrl, started.Link), endsAt = started.Work.LinkEndsAt,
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
                    (bare ? " Its page has no pictures yet: offer to add a cover and screenshots with ayrport_save_artwork." : ""),
                "Failed" => "Tell the person what went wrong. Save again with titleId when it is fixed.",
                _ => "Ayrport is checking it. Check ayrport_upload_status every few seconds until it is Ready."
            }
        };
    }
}
