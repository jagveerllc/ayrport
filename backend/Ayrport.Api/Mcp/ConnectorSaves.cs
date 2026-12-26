using System.ComponentModel;
using System.Globalization;
using System.Text;
using Ayrport.Api.Auth;
using Ayrport.Api.Endpoints;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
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
    [property: Description("The picture as a complete SVG with its xmlns and a viewBox: shapes, paths, gradients, animate and animateTransform. No text, CSS, filters, scripts or links. Leave it out for a PNG, JPEG or WebP file.")] string? Svg = null);

public sealed partial class ConnectorTools
{
    private const string TitleHint = "The name of a new title. Leave it out with titleId.";
    private const string TitleIdHint = "Adds a new version to this title instead of making a new one. Its listing stays as it is.";
    private const string DescriptionHint = "What the listing of a new title says, up to 2,000 characters";
    private const string VersionHint = "A short label for this version, such as 1.2";
    private const string DetailsHint = "The byline, language and notes on the page";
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
        var edition = (await EditionAsync(grant, details, ct)) with { Text = text, Excerpt = excerpt };
        Check(edition.Validate(PublicationKinds.Poem), version);
        var poem = await TitleAsync(grant, PublicationKinds.Poem, titleId, title, description, null, ct);
        return await OnDraftAsync(poem, async () =>
        {
            var id = Guid.CreateVersion7();
            var made = await sender.Send(new CreateEditionCommand(grant.Subject, grant.WorkspaceId, poem.Id, edition,
                !grant.CanPublish, new DraftedEdition(id, version)), ct);
            if (made.Outcome != EditionOutcome.Ok) throw ApiProblems.Of(NativeEndpoints.Problem(made));
            return Result(await SavedAsync(grant, poem, id, ct));
        });
    });

    [McpServerTool(Name = "ayrport_save_graphic", Title = "Save a graphic", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [McpMeta("securitySchemes", JsonValue = Write), McpMeta("ui", JsonValue = Ui), McpMeta("openai/outputTemplate", GamesResource.Uri)]
    [McpMeta("openai/fileParams", JsonValue = """["files"]""")]
    [Description("Save an illustration, photo or series of 1 to 8 pictures, as a new title or a new version. Describe every picture. Draw one as SVG, or use PNG, JPEG or WebP files of at least 320 by 180 pixels and up to 16 MiB. Files from this chat go to the pictures without svg, in order." + Afterwards + Missing)]
    public Task<CallToolResult> SaveGraphic(PictureInput[] pictures, [Description("The picture files from this chat")] ChatFile[]? files = null,
        [Description(TitleHint)] string? title = null, [Description(DescriptionHint)] string? description = null,
        [Description("People may download the pictures")] bool allowDownload = false,
        [Description(DetailsHint)] WorkDetails? details = null,
        [Description(TitleIdHint)] Guid? titleId = null, [Description(VersionHint)] string? version = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        if (pictures.Length is 0 or > GameMediaLimits.MaxGalleryImages)
            throw new McpException($"Describe 1 to {GameMediaLimits.MaxGalleryImages} pictures.");
        var waiting = new Queue<ChatFile>(files ?? []);
        if (waiting.Count > pictures.Count(picture => string.IsNullOrEmpty(picture.Svg)))
            throw new McpException("Describe each file in pictures.");
        var contents = new List<object?>();
        foreach (var picture in pictures)
        {
            if (string.IsNullOrEmpty(picture.Svg)) contents.Add(waiting.TryDequeue(out var file) ? file : null);
            else
            {
                var svg = Encoding.UTF8.GetBytes(picture.Svg);
                try { VectorGraphic.Read(svg); }
                catch (MediaRejectedException error) { throw new McpException($"Picture {contents.Count + 1}: {error.Message}"); }
                contents.Add(svg);
            }
        }
        var edition = (await EditionAsync(grant, details, ct)) with { AllowDownload = allowDownload };
        var plan = new WorkPlan(edition, [.. pictures.Select(picture => Picture(picture.AltText, picture.Caption))], version, !grant.CanPublish);
        return await SaveFilesAsync(grant, PublicationKinds.Image, titleId, title, description, null, plan, contents, ct);
    });

    [McpServerTool(Name = "ayrport_save_track", Title = "Save a music track", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [McpMeta("securitySchemes", JsonValue = Write), McpMeta("ui", JsonValue = Ui), McpMeta("openai/outputTemplate", GamesResource.Uri)]
    [McpMeta("openai/fileParams", JsonValue = """["recording","cover"]""")]
    [Description("Save a song or another recording of up to 15 minutes, as a new title or a new version. The recording is an MP3 or WAV file of up to 96 MB, and its cover a PNG, JPEG or WebP picture." + Afterwards + Missing)]
    public Task<CallToolResult> SaveTrack([Description("The MP3 or WAV file from this chat")] ChatFile? recording = null,
        [Description("The cover picture from this chat")] ChatFile? cover = null,
        [Description("Describes the cover for people who can't see it. Leave it out for a track without a cover.")] string? coverAltText = null,
        [Description("The lyrics, or a transcript")] string? lyrics = null,
        [Description("Where the sample starts that people hear while they browse, in seconds")] int? sampleStartSeconds = null,
        [Description("How long the sample is: 5 to 30 seconds")] int? sampleSeconds = null,
        [Description(TitleHint)] string? title = null, [Description(DescriptionHint)] string? description = null,
        [Description(DetailsHint)] WorkDetails? details = null,
        [Description(TitleIdHint)] Guid? titleId = null, [Description(VersionHint)] string? version = null,
        CancellationToken ct = default) => Execute(async grant =>
    {
        if (cover is not null && string.IsNullOrWhiteSpace(coverAltText)) throw new McpException("Describe the cover in coverAltText.");
        if (sampleStartSeconds.HasValue != sampleSeconds.HasValue ||
            sampleStartSeconds is { } start && !AudioArtifact.ValidClip(start, sampleSeconds!.Value))
            throw ApiProblems.Of(AudioEndpoints.Problem(TrackOutcome.InvalidClip));
        var edition = (await EditionAsync(grant, details, ct)) with { Lyrics = lyrics };
        List<WorkFile> files = [new(WorkFileKinds.Recording, ClipStartSeconds: sampleStartSeconds, ClipDurationSeconds: sampleSeconds)];
        if (!string.IsNullOrWhiteSpace(coverAltText)) files.Add(Picture(coverAltText, null));
        return await SaveFilesAsync(grant, PublicationKinds.Track, titleId, title, description, null,
            new WorkPlan(edition, [.. files], version, !grant.CanPublish), [recording, cover], ct);
    });

    private static WorkFile Picture(string? altText, string? caption) =>
        !MediaText.IsAltText(altText) ? throw new McpException(MediaText.AltTextRule)
        : !MediaText.IsCaption(caption) ? throw new McpException(MediaText.CaptionRule)
        : new WorkFile(WorkFileKinds.Picture, altText!.Trim(), MediaText.Caption(caption));

    private async Task<string> AuthorAsync(AgentGrant grant, CancellationToken ct) =>
        Name((await makers.FindAsync([grant.WorkspaceId], grant.Subject, ct)).GetValueOrDefault(grant.WorkspaceId)?.Profile) ?? grant.Name;

    private async Task<EditionInput> EditionAsync(AgentGrant grant, WorkDetails? details, CancellationToken ct)
    {
        details ??= new WorkDetails();
        return new EditionInput
        {
            Author = string.IsNullOrWhiteSpace(details.Author) ? await AuthorAsync(grant, ct) : details.Author, Language = details.Language,
            Tags = details.Tags ?? [], Credits = details.Credits, Process = details.Process, License = details.License,
            ContentNotes = details.ContentNotes
        };
    }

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

    /// <summary>
    /// Keeps the plan and takes the files that are here: bytes, or a file of the chat. The person sends the others with
    /// the link, and also those that couldn't be used.
    /// </summary>
    private async Task<CallToolResult> SaveFilesAsync(AgentGrant grant, string kind, Guid? titleId, string? title, string? description,
        StoryMetadata? story, WorkPlan plan, IReadOnlyList<object?> contents, CancellationToken ct)
    {
        Check(plan.WithFiles()?.Validate(kind), plan.Version);
        // A build counts when it arrives.
        if (plan.Edition is not null && contents.Any(content => content is not null)) Count(grant);
        var saved = await TitleAsync(grant, kind, titleId, title, description, story, ct);
        return await OnDraftAsync(saved, async () =>
        {
            var started = Value(await sender.Send(new StartWorkCommand(grant.Subject, grant.WorkspaceId, saved.Id, plan), ct));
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
            return Result(await SavedAsync(grant, saved, started.Work.Id, ct, started, string.Join(" ", problems)));
        });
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
        return new
        {
            titleId = title.Id, kind = KindName(title.Kind), title = title.Title, title.IsPublished, url = StudioUrl(grant, title.Id, title.Kind),
            uploadId, version.Status, version.ReleaseId,
            previewUrl = version.ReleaseId is { } release ? PreviewUrl(title.Id, title.Kind, release) : null,
            problem = version.Problem ?? (problems.Length > 0 ? problems : null),
            missingFiles = missing.Length == 0 ? null : missing.Select(file => new { file.Index, file.Item.Kind, description = file.Item.AltText }),
            upload = missing.Length == 0 || started is null ? null : new
            {
                page = WorkLinks.Page(app.PublicUrl, started.Link), endsAt = started.Work.LinkEndsAt,
                address = app.PublicUrl + UploadLinkEndpoints.Path, key = started.Link,
                command = $"curl -X POST -T FILE -H '{UploadLinkEndpoints.Header}: {started.Link}' {app.PublicUrl}{UploadLinkEndpoints.Path}/files/{missing[0].Index}"
            },
            next = version.Status switch
            {
                "Waiting" when started is null =>
                    "Files are missing. The person adds them with the link they got, which works for an hour. Save again with titleId for a new link.",
                "Waiting" => "Give the person upload.page as a link. They add the missing files there, without signing in, or in the box that this chat shows. " +
                    "If you have the files and a shell that reaches the internet, run upload.command for each. Then check ayrport_upload_status.",
                "Ready" when title.IsPublished => "Show the person the private preview. The published version stays until they ask you to publish this one.",
                "Ready" => "Show the person the private preview. Publish it only when they ask, for the audience they choose.",
                "Failed" => "Tell the person what went wrong. Save again with titleId when it is fixed.",
                _ => "Ayrport is checking it. Check ayrport_upload_status every few seconds until it is Ready."
            }
        };
    }
}
