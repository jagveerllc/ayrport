using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Format;
using Ayrport.Infrastructure.Database;
using Ayrport.Infrastructure.Works;
using Jagveer.Platform.Contracts.Problems;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Ayrport.Api.Delivery;

/// <summary>A file of a draft on its way to a browser: what somebody typed, or a file of the project.</summary>
internal sealed record TestFile(string Type, long Bytes, string Sha256, byte[]? Text, Guid Stored);

/// <summary>A draft as the version that it would become, checked by the same rules.</summary>
internal sealed record TestWork(WorkContents Contents, string Fingerprint, IReadOnlyDictionary<string, TestFile> Files);

/// <summary>
/// The drafts that somebody tries right now. A page asks for its files one by one, so a draft is read and checked once and not
/// for each of them.
/// </summary>
internal sealed class ArtifactTestFiles : IDisposable
{
    private readonly MemoryCache works = new(new MemoryCacheOptions { SizeLimit = 64 * 1024 * 1024 });

    internal static bool Current(DraftSnapshot? snapshot, Guid revision, long releaseRevision) =>
        snapshot?.Draft is { } draft && snapshot.ReleaseRevision == releaseRevision && draft.Revision == revision &&
        draft.ReleaseRevision == releaseRevision.ToString(CultureInfo.InvariantCulture) &&
        WorkProject.Ready(draft.Content) && WorkProject.MatchesFiles(draft.Content, draft.Files);

    /// <summary>Null when the draft is another one by now, or no work can be made of it yet.</summary>
    /// <exception cref="RuleException">It can't play, with the reason.</exception>
    public async Task<TestWork?> FindAsync(IServiceProvider services, Guid workId, Guid revision, long releaseRevision, CancellationToken ct)
    {
        var drafts = services.GetRequiredService<IDraftStore>();
        if (!(await drafts.StateAsync(workId, ct)).Matches(revision, releaseRevision)) return null;
        if (works.TryGetValue((workId, revision, releaseRevision), out TestWork? ready)) return ready;
        var snapshot = await drafts.FindAsync(workId, ct);
        if (!Current(snapshot, revision, releaseRevision)) return null;
        var db = services.GetRequiredService<AyrportDbContext>();
        var stored = (await db.WorkDraftFiles.AsNoTracking()
                .Where(file => file.WorkId == workId && file.Stored && file.ExpiresAt == null)
                .Select(file => new { file.Sha256, file.Id, file.Bytes }).ToListAsync(ct))
            .DistinctBy(file => file.Sha256).ToDictionary(file => file.Sha256, StringComparer.Ordinal);
        if (snapshot!.Draft!.Files.Any(sha256 => !stored.ContainsKey(sha256))) return null;

        var title = await db.Works.Where(work => work.Id == workId).Select(work => work.FileId ?? work.Id).SingleAsync(ct);
        TestWork work;
        try { work = await ReadAsync(snapshot.Draft.Content, title, sha256 => new DraftFile(stored[sha256].Id, stored[sha256].Bytes), ct); }
        catch (AyrException error) { throw ProjectParts.Refusal(error); }
        works.Set((workId, revision, releaseRevision), work, new MemoryCacheEntryOptions
        {
            Size = 4096 + work.Files.Values.Sum(file => 512L + (file.Text?.Length ?? 0)), SlidingExpiration = TimeSpan.FromMinutes(5)
        });
        return work;
    }

    /// <exception cref="AyrException">It can't play, with the reason.</exception>
    internal static async Task<TestWork> ReadAsync(JsonElement project, Guid id, Func<string, DraftFile> stored, CancellationToken ct = default)
    {
        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var parts = ProjectParts.Of(project, (path, sha256) =>
        {
            var file = stored(sha256);
            ids[path] = file.Id;
            return new AyrPart(path, _ => throw new InvalidOperationException("Its size is known.")) { Known = (file.Bytes, sha256) };
        });
        ProjectParts.LeaveOutWords(parts, WorkProject.Text(project, WorkProject.Contents)!, id);
        var draft = await AyrPack.CheckAsync(parts, ct);
        var types = draft.Contents.GetProperty("files").EnumerateArray()
            .ToDictionary(file => file.GetProperty("path").GetString()!, file => file.GetProperty("type").GetString()!, StringComparer.Ordinal);
        var files = new Dictionary<string, TestFile>(StringComparer.Ordinal);
        // What a work never gets isn't in its list: ayr.json, and what it was made from.
        foreach (var part in parts.Where(part => types.ContainsKey(part.Name)))
        {
            if (part.Known is { } known)
            {
                files.Add(part.Name, new(types[part.Name], known.Size, known.Sha256, null, ids[part.Name]));
                continue;
            }
            using var text = new MemoryStream();
            await using (var content = await part.OpenAsync(ct)) await content.CopyToAsync(text, ct);
            var bytes = text.ToArray();
            files.Add(part.Name, new(types[part.Name], bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes, Guid.Empty));
        }
        return new(WorkContents.Read(WorkContents.Keep(draft.Contents)), draft.Fingerprint, files);
    }

    public void Dispose() => works.Dispose();
}
