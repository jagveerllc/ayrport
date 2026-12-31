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
    [Description("Read an immutable release. Select text files by paths. Binary files are only listed. For private Studio source, request project access separately.")]
    public Task<CallToolResult> ReadVersion(Guid titleId, [Description("A release from ayrport_title. The newest, unless given.")] Guid? releaseId = null,
        [Description("Up to 20 files of an artifact to read")] string[]? paths = null,
        [Description("With one path: where to go on in a long file, from its nextOffset")] int offset = 0,
        CancellationToken ct = default) => Execute(async grant =>
    {
        CheckPages(paths, offset);
        var title = await FindAsync(grant, titleId, ct);
        var release = releaseId ?? (Value(await sender.Send(new ListReleasesQuery(grant.Subject, grant.WorkspaceId, titleId, 0, 1), ct)) is [{ } newest]
            ? newest.Id : throw new McpException("The title has no version yet."));
        var found = await sender.Send(new GetReleasePackageQuery(grant.Subject, grant.WorkspaceId, titleId, release), ct);
        var package = found is { Outcome: RetentionOutcome.Ok, Value: { } files }
            ? await ReadPackageAsync(files, paths ?? [], offset, ct) : throw NoVersion();
        return Result(new
        {
            titleId, kind = "artifact", title = title.Title, releaseId = release, active = release == title.ActiveReleaseId,
            previewUrl = PreviewUrl(titleId, release), package
        });
    });

    private static void CheckPages(string[]? paths, int offset)
    {
        if (offset < 0) throw new McpException("Use a non-negative offset.");
        if (paths is { Length: > 20 }) throw new McpException("Read up to 20 files at a time.");
        if (offset > 0 && paths is not { Length: 1 }) throw new McpException("Send the one path that offset belongs to.");
    }

    private static McpException NoVersion() => new("The title has no such version. ayrport_title lists them.");

    private async Task<object> ReadPackageAsync(ReleasePackageFiles package, string[] paths, int offset, CancellationToken ct)
    {
        // Recorded paths passed the package checks when the release was made; refuse anything else regardless.
        var files = package.Files.Where(file => PackagePath.IsSafe(file.Path)).ToDictionary(file => file.Path);
        if (paths.FirstOrDefault(path => !files.ContainsKey(path)) is { } unknown)
            throw new McpException($"The version has no file {unknown}. Read it without paths for the list.");
        if (paths.FirstOrDefault(path => !IsText(files[path])) is { } binary)
            throw new McpException($"{binary} isn't a text file of up to {MaxFileBytes / (1024 * 1024)} MiB.");
        if (!releases.CanRead(package.ReleaseId, files.Keys)) throw new McpException("This version can't be read right now. Try again later.");

        if (paths.Length == 0)
        {
            var all = files.Values.Where(IsText).ToArray();
            // All of a small game, or the page that a larger one starts with.
            paths = all.Sum(file => file.Bytes) <= MaxText ? [.. all.Select(file => file.Path)]
                : files.TryGetValue("index.html", out var page) && page.Bytes <= MaxText ? [page.Path] : [];
        }
        var (contents, notRead) = await PagesAsync(paths, offset,
            path => ReadTextAsync(stream => releases.CopyAsync(package.ReleaseId, path, stream, ct)));
        return new
        {
            fileCount = files.Count, files = files.Values.Take(MaxListed).Select(file => new { file.Path, file.Bytes }), contents, notRead
        };
    }

    /// <summary>As much of the files as fits in one answer, and the files that don't.</summary>
    private static async Task<(List<object> Contents, List<string>? NotRead)> PagesAsync(string[] paths, int offset, Func<string, Task<string?>> read)
    {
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
            if (await read(path) is not { } text)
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
        return (contents, left.Count > 0 ? left : null);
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
