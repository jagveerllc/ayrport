using System.ComponentModel;
using System.Text;
using Ayrport.Api.Auth;
using Ayrport.Application.Publishing;
using Ayrport.Application.Retention;
using Ayrport.Application.Works;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Ayrport.Api.Mcp;

/// <summary>
/// What is in a version of a title, for the people who make it: an assistant can only change a work that it can read. It
/// needs the permission to edit, because a connection that only reads has no use for the files of a game.
/// </summary>
public sealed partial class ConnectorTools
{
    /// <summary>About what an assistant takes in one answer.</summary>
    private const int MaxText = 100_000;
    private const int MaxListed = 500;
    private const int MaxFileBytes = 4 * 1024 * 1024;

    [McpServerTool(Name = "ayrport_read_version", Title = "Read what is in a version", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [McpMeta("securitySchemes", JsonValue = Write)]
    [Description("Read the contents of one of the workspace's own titles, to make its next version from them: the text of a poem, the pictures of a graphic, the lyrics of a track, the scenes of a story in the form in which they are saved, or the files of a game, with the text of those that fit. Name files in paths to read them. Pictures, sound and other binary files are only listed.")]
    public Task<CallToolResult> ReadVersion(Guid titleId, [Description("A release from ayrport_title. The newest, unless given.")] Guid? releaseId = null,
        [Description("Up to 20 files of a game or story to read")] string[]? paths = null,
        [Description("With one path: where to go on in a long file, from its nextOffset")] int offset = 0,
        CancellationToken ct = default) => Execute(async grant =>
    {
        if (offset < 0) throw new McpException("Use a non-negative offset.");
        if (paths is { Length: > 20 }) throw new McpException("Read up to 20 files at a time.");
        if (offset > 0 && paths is not { Length: 1 }) throw new McpException("Send the one path that offset belongs to.");
        var title = await FindAsync(grant, titleId, ct);
        var release = releaseId ?? (Value(await sender.Send(new ListReleasesQuery(grant.Subject, grant.WorkspaceId, titleId, 0, 1), ct)) is [{ } newest]
            ? newest.Id : throw new McpException("The title has no version yet."));
        object? edition = null, package = null;
        if (PublicationKinds.IsNative(title.Kind))
            edition = await ReadEditionAsync(title, await sender.Send(new ExportEditionQuery(grant.Subject, grant.WorkspaceId, titleId, release), ct), ct);
        else
        {
            var found = await sender.Send(new GetReleasePackageQuery(grant.Subject, grant.WorkspaceId, titleId, release), ct);
            package = found is { Outcome: RetentionOutcome.Ok, Value: { } files }
                ? await ReadPackageAsync(title.Kind, files, paths ?? [], offset, ct) : throw NoVersion();
        }
        return Result(new
        {
            titleId, kind = KindName(title.Kind), title = title.Title, releaseId = release, active = release == title.ActiveReleaseId,
            previewUrl = PreviewUrl(titleId, title.Kind, release), edition, package
        });
    });

    private static McpException NoVersion() => new("The title has no such version. ayrport_title lists them.");

    private async Task<object> ReadEditionAsync(StudioGameView title, EditionExport? export, CancellationToken ct)
    {
        if (export?.Edition is not { } edition) throw NoVersion();
        var room = MaxText;
        var pictures = new List<object>();
        foreach (var image in edition.Images)
        {
            var svg = image.MediaType == "image/svg+xml" && !title.IsHidden ? await ReadTextAsync(
                stream => media.CopyRenditionAsync(image.Id, "full", stream, ct, svg: true)) : null;
            if (svg?.Length > room) svg = null;
            room -= svg?.Length ?? 0;
            pictures.Add(new { image.Id, image.AltText, image.Caption, type = image.MediaType, svg });
        }
        return new
        {
            details = Details(edition), edition.Text, edition.Excerpt, pictures = pictures.Count > 0 ? pictures : null,
            allowDownload = title.Kind == PublicationKinds.Image ? edition.AllowDownload : (bool?)null,
            edition.Lyrics, edition.DurationSeconds, sampleStartSeconds = edition.ClipStartSeconds, sampleSeconds = edition.ClipDurationSeconds
        };
    }

    private async Task<object> ReadPackageAsync(string kind, ReleasePackageFiles package, string[] paths, int offset, CancellationToken ct)
    {
        // Recorded paths passed the package checks when the release was made; refuse anything else regardless.
        var files = package.Files.Where(file => PackagePath.IsSafe(file.Path)).ToDictionary(file => file.Path);
        if (paths.FirstOrDefault(path => !files.ContainsKey(path)) is { } unknown)
            throw new McpException($"The version has no file {unknown}. Read it without paths for the list.");
        if (paths.FirstOrDefault(path => !IsText(files[path])) is { } binary)
            throw new McpException($"{binary} isn't a text file of up to {MaxFileBytes / (1024 * 1024)} MiB.");
        if (!releases.CanRead(package.ReleaseId, files.Keys)) throw new McpException("This version can't be read right now. Try again later.");

        if (paths.Length == 0 && kind == PublicationKinds.Story && await ReadScenesAsync(package.ReleaseId, files, ct) is { } story) return story;
        if (paths.Length == 0)
        {
            var all = files.Values.Where(IsText).ToArray();
            // All of a small game, or the page that a larger one starts with.
            paths = all.Sum(file => file.Bytes) <= MaxText ? [.. all.Select(file => file.Path)]
                : files.TryGetValue("index.html", out var page) && page.Bytes <= MaxText ? [page.Path] : [];
        }
        var room = MaxText;
        var contents = new List<object>();
        var left = new List<string>();
        foreach (var path in paths.Distinct())
        {
            if (room == 0)
            {
                left.Add(path);
                continue;
            }
            if (await ReadTextAsync(stream => releases.CopyAsync(package.ReleaseId, path, stream, ct)) is not { } text)
            {
                contents.Add(new { path, problem = "This file isn't UTF-8 text." });
                continue;
            }
            if (offset > text.Length) throw new McpException($"{path} ends at {text.Length}.");
            var end = Math.Min(text.Length, offset + room);
            // Half of an emoji can't be sent.
            if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end--;
            contents.Add(new { path, text = text[offset..end], nextOffset = end < text.Length ? end : (int?)null });
            room -= end - offset;
        }
        return new
        {
            fileCount = files.Count, files = files.Values.Take(MaxListed).Select(file => new { file.Path, file.Bytes }), contents,
            notRead = left.Count > 0 ? left : null
        };
    }

    /// <summary>
    /// The scenes of a story that was made from scenes; null for one that was built another way, or is more than one answer or
    /// <c>ayrport_save_story</c> takes. Its files can still be read one by one.
    /// </summary>
    private async Task<object?> ReadScenesAsync(Guid releaseId, Dictionary<string, PackageFile> files, CancellationToken ct)
    {
        var art = files.Values.Where(file => file.Path.StartsWith("art/", StringComparison.Ordinal) && IsText(file)).ToArray();
        if (!files.TryGetValue("story.json", out var data) || !IsText(data) || art.Sum(file => file.Bytes) > StoryBuild.MaxBytes) return null;
        using var story = new MemoryStream();
        await releases.CopyAsync(releaseId, data.Path, story, ct);
        var drawings = new Dictionary<string, string>();
        foreach (var file in art)
            if (await ReadTextAsync(stream => releases.CopyAsync(releaseId, file.Path, stream, ct)) is { } svg) drawings[file.Path] = svg;
        if (StoryBuild.Read(story.ToArray(), drawings) is not { } scenes) return null;
        var room = MaxText - scenes.Sum(scene => scene.Text.Length);
        if (room < 0) return null;
        return new
        {
            scenes = scenes.Select(scene =>
            {
                var fits = scene.Svg is null || scene.Svg.Length <= room;
                if (fits) room -= scene.Svg?.Length ?? 0;
                return new
                {
                    scene.Id, scene.Title, scene.Text, scene.Choices, scene.Next, Svg = fits ? scene.Svg : null, scene.AltText,
                    // Its drawing would be too much for one answer.
                    svgPath = fits ? null : $"art/{scene.Id}.svg"
                };
            }).ToArray(),
            note = "ayrport_save_story takes these scenes with titleId. Where there is an svgPath, read that file with paths first, or the drawing is lost."
        };
    }

    private static bool IsText(PackageFile file) => file.Bytes <= MaxFileBytes && Path.GetExtension(file.Path).ToLowerInvariant() is
        ".html" or ".htm" or ".css" or ".js" or ".mjs" or ".json" or ".txt" or ".svg" or ".md" or ".xml" or ".csv" or ".glsl" or ".vert" or ".frag";

    private static async Task<string?> ReadTextAsync(Func<Stream, Task> copy)
    {
        using var content = new MemoryStream();
        await copy(content);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content.GetBuffer(), 0, (int)content.Length); }
        catch (DecoderFallbackException) { return null; }
    }
}
